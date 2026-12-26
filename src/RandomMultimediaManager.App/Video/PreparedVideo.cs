using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using LibVLCSharp.WPF;
using RandomMultimediaManager.Core;
using VlcMedia = LibVLCSharp.Shared.Media;
using MediaType = RandomMultimediaManager.Core.MediaType;

namespace RandomMultimediaManager.App.Video;

public sealed record VideoOperation(Guid SessionId, Guid OperationId, Guid ItemId);
public sealed record VideoVisit(VideoOperation Operation, Guid VisitId);
public enum VideoPreparationStatus { Ready, Failed, Cancelled }
public sealed record VideoPreparation(VideoPreparationStatus Status, PreparedVideo? Video, string? Error);
public sealed record VideoSnapshot(VideoVisit Visit, PlaybackProgress Progress, long DurationMs,
    VLCState State, int Volume, bool Muted, float Rate, bool Seekable, string? Error);

/// <summary>
/// One owned decoder and its permanently attached HWND. All public calls require the owning
/// WPF dispatcher. The caller owns at most current + one candidate; T11 owns session/DB policy.
/// </summary>
public sealed class PreparedVideo : IAsyncDisposable
{
    private sealed record LoadedExternalSubtitle(int TrackId, string EncodingName, string? TemporaryPath);

    private readonly Dispatcher dispatcher;
    private readonly Panel parent;
    private readonly LibVLC engine;
    private readonly VlcMedia media;
    private readonly MediaPlayer player;
    private readonly VideoView view;
    private readonly ConcurrentQueue<string> logs = new();
    private readonly ConcurrentQueue<string> audioLogs = new();
    private readonly EventHandler<EventArgs> errorHandler;
    private readonly EventHandler<LogEventArgs> logHandler;
    private readonly CancellationToken preparationCancellation;
    private readonly Dictionary<string, LoadedExternalSubtitle> loadedExternalSubtitles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> temporarySubtitleFiles = new();
    private VideoVisit? visit;
    private bool ready;
    private bool retiring;
    private int failed;
    private Task? disposal;
    private readonly HashSet<Task> ownedIo = [];
    private long lastValidPosition;
    private bool ioClosing;
    public void SetExitRequested(bool value) { dispatcher.VerifyAccess(); ioClosing = value; }
    // Deterministic delay injection via reflection in the Windows verification host only.
    private Func<string, Task>? BeforeIo { get; set; }
    private async Task<T> NativeAsync<T>(string stage, Func<T> action)
    {
        if (BeforeIo is { } before) await before(stage);
        if (ioClosing || retiring) throw new InvalidOperationException("종료/해제 중에는 새 미디어 IO를 시작하지 않습니다.");
        return await Task.Run(action);
    }
    public Task WhenIdleAsync() => Task.WhenAll(ownedIo.ToArray());
    private long? completedPosition;
    private int desiredVolume;
    private bool desiredMuted = true;
    private static bool privacyMuted;
    private static readonly HashSet<PreparedVideo> live = [];
    // Keep LibVLC initialized across gaps between visits. This instance never owns media or a player.
    private static readonly Lock runtimeGate = new();
    private static LibVLC? runtimeAnchor;

    // Called by the host only after all preparation and per-file disposal have drained.
    public static Task ShutdownRuntimeAsync() => Task.Run(() =>
    {
        lock (runtimeGate)
        {
            var anchor = runtimeAnchor;
            runtimeAnchor = null;
            anchor?.Dispose();
        }
    });

    public static bool PrivacyMuted => privacyMuted;
    public bool AppMuted => desiredMuted;
    public static void SetPrivacyMuted(bool value)
    {
        privacyMuted = value;
        foreach (var video in live.ToArray())
        {
            video.dispatcher.VerifyAccess();
            if (!video.retiring && video.visit is not null && !video.RestoredCompleted)
                video.ApplyAudio();
        }
    }
    private string preparationStage = "native initialization";

    public VideoOperation Operation { get; }
    public string Path { get; }
    public bool HardwareRequested { get; }
    public string NativeVersion { get; }
    public bool AudioUnavailable { get; }
    public bool RestoredCompleted => completedPosition.HasValue;
    public string? Notice => AudioUnavailable
        ? "사운드 재생 장치가 없어 영상만 재생합니다. 소리를 사용하려면 장치 연결 후 파일을 다시 여세요."
        : null;
    public int PreparedVideoBlocks { get; private set; }
    public int PreparedAudioBlocks { get; private set; }
    public string[] Diagnostics => logs.ToArray();

    private PreparedVideo(Panel parent, VideoOperation operation, string path, bool hardware,
        CancellationToken cancellation, LibVLC engine, VlcMedia media, MediaPlayer player, bool audioUnavailable)
    {
        this.parent = parent;
        dispatcher = parent.Dispatcher;
        Operation = operation;
        Path = path;
        HardwareRequested = hardware;
        preparationCancellation = cancellation;
        this.engine = engine;
        this.media = media;
        this.player = player;
        NativeVersion = engine.Version;
        AudioUnavailable = audioUnavailable;
        // Never call native APIs, dispatch synchronously, or mutate another slot from a VLC callback.
        errorHandler = (_, _) => Interlocked.Exchange(ref failed, 1);
        logHandler = (sender, e) =>
        {
            string entry = $"{DateTimeOffset.UtcNow:O} {e.Level}: {e.Message}";
            logs.Enqueue(entry);
            while (logs.Count > 160) logs.TryDequeue(out _);
            // Keep audio evidence separate from verbose GPU initialization messages.
            if (new[] { "audio", "directsound", "ac3", "a52", "spdif" }.Any(term =>
                e.Message.Contains(term, StringComparison.OrdinalIgnoreCase)))
            {
                audioLogs.Enqueue(entry);
                while (audioLogs.Count > 120) audioLogs.TryDequeue(out _);
            }
        };
        player.EncounteredError += errorHandler;
        engine.Log += logHandler;
        view = new VideoView { Visibility = Visibility.Hidden };
        parent.Children.Add(view);
        live.Add(this);
    }

    public static async Task<VideoPreparation> PrepareAsync(Panel parent, VideoOperation operation,
        string path, PlaybackProgress? progress, bool hardware, CancellationToken cancellation)
    {
        parent.Dispatcher.VerifyAccess();
        PreparedVideo? owned = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (operation.SessionId == Guid.Empty || operation.OperationId == Guid.Empty || operation.ItemId == Guid.Empty)
                throw new ArgumentException("미디어 작업 토큰이 비어 있습니다.");
            progress?.Validate();
            if (progress is not null && progress.MediaType != MediaType.Video)
                throw new ArgumentException("영상 진행 위치가 필요합니다.");
            if (!System.IO.Path.IsPathFullyQualified(path))
                throw new ArgumentException("영상 경로는 절대 경로여야 합니다.", nameof(path));
            await Task.Run(() => { cancellation.ThrowIfCancellationRequested(); _ = File.GetAttributes(path); }, cancellation);
            cancellation.ThrowIfCancellationRequested();

            // Separate instances prevent a candidate's volume/configuration from changing current.
            // The selected output starts muted before its first buffer; do not rely on pre-Play Mute.
            var resources = await Task.Run(() => CreateNative(path, hardware));
            try { owned = new PreparedVideo(parent, operation, path, hardware, cancellation,
                resources.Engine, resources.Media, resources.Player, resources.AudioUnavailable); }
            catch { await Task.Run(() => { resources.Player.Dispose(); resources.Media.Dispose(); resources.Engine.Dispose(); }); throw; }
            cancellation.ThrowIfCancellationRequested();
            parent.UpdateLayout();
            await parent.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            owned.preparationStage = "hidden HWND";
            owned.view.MediaPlayer = owned.player;
            if (owned.player.Hwnd == IntPtr.Zero)
                throw new InvalidOperationException("숨김 WPF 영상 HWND 생성 실패: T02 준비 계약 검증 필요.");
            cancellation.ThrowIfCancellationRequested();
            if (!await Task.Run(() => owned.player.Play())) throw new InvalidOperationException("엔진이 재생 시작을 거부했습니다.");
            owned.preparationStage = "video/audio decode and output";
            await owned.WaitForDecodedAsync(cancellation);
            owned.player.Mute = true;
            owned.preparationStage = "restore position";
            long requested = progress?.VideoPositionMs ?? 0;
            // Approved terminal restoration: keep a decoded start paused for explicit replay,
            // but expose only the saved end position and no first frame on activation.
            if (owned.player.Length > 0 && requested >= owned.player.Length)
                owned.completedPosition = owned.player.Length;
            await owned.RestorePositionAsync(owned.completedPosition.HasValue ? 0 : requested, cancellation);
            if (!owned.AudioUnavailable && owned.media.Tracks.Any(t => t.TrackType == TrackType.Audio) &&
                (!owned.player.Mute || owned.player.Volume != 0))
                throw new InvalidOperationException("준비 출력의 음소거/볼륨 0 확인 실패.");
            cancellation.ThrowIfCancellationRequested();
            owned.CheckFailure();
            owned.PreparedVideoBlocks = owned.media.Statistics.DecodedVideo;
            owned.PreparedAudioBlocks = owned.media.Statistics.DecodedAudio;
            owned.lastValidPosition = owned.completedPosition ?? Math.Max(0, owned.player.Time);
            owned.ready = true;
            return new(VideoPreparationStatus.Ready, owned, null);
        }
        catch (Exception ex)
        {
            // Capture before Stop/Dispose replace the useful messages with teardown logs.
            string evidence = owned is null ? "" : "\n" + owned.PreparationEvidence() +
                "\n" + string.Join("\n", owned.Diagnostics.TakeLast(24));
            if (owned is not null) await owned.DisposeAsync();
            return cancellation.IsCancellationRequested
                ? new(VideoPreparationStatus.Cancelled, null, null)
                : new(VideoPreparationStatus.Failed, null, ex.Message + evidence);
        }
    }

    private static (LibVLC Engine, VlcMedia Media, MediaPlayer Player, bool AudioUnavailable) CreateNative(string path, bool hardware)
    {
        lock (runtimeGate)
        {
            if (runtimeAnchor is null)
            {
                LibVLCSharp.Shared.Core.Initialize();
                runtimeAnchor = new LibVLC(false, "--no-audio", "--no-volume-save");
            }
        }
        bool audioUnavailable = !WindowsAudioEndpoint.IsAvailable();
        var options = new List<string> { audioUnavailable ? "--no-audio" : "--audio", "--aout=directsound,none", "--directx-volume=0",
            "--no-spdif", "--no-volume-save", "--no-video-title-show", "--no-sub-autodetect-file", "--stats" };
        // The native AVI demuxer can split AC3 frames and cause repeated audio format changes.
        if (System.IO.Path.GetExtension(path).Equals(".avi", StringComparison.OrdinalIgnoreCase))
            options.Add("--demux=avformat");
        // Limit read-ahead on local hardware playback so the paused D3D11VA decoder
        // can return its H.264 surfaces during a hand-off without stalling Stop.
        if (hardware && System.IO.Path.GetPathRoot(path) is { Length: 3 } root &&
            new DriveInfo(root).DriveType == DriveType.Fixed)
            options.Add("--file-caching=175");
        var engine = new LibVLC(true, options.ToArray());
        VlcMedia? media = null;
        MediaPlayer? player = null;
        try
        {
            media = new VlcMedia(engine, path, FromType.FromPath);
            player = new MediaPlayer(engine) { Media = media, EnableHardwareDecoding = hardware,
                EnableKeyInput = false, EnableMouseInput = false, Mute = true, Volume = 0 };
            return (engine, media, player, audioUnavailable);
        }
        catch { player?.Dispose(); media?.Dispose(); engine.Dispose(); throw; }
    }

    private Task WaitForDecodedAsync(CancellationToken cancellation) => WaitAsync(() =>
    {
        var stats = media.Statistics;
        bool hasAudio = media.Tracks.Any(t => t.TrackType == TrackType.Audio);
        return player.State == VLCState.Playing && player.CanPause && player.VoutCount > 0 &&
            stats.DecodedVideo > 0 && (AudioUnavailable || !hasAudio || (stats.DecodedAudio > 0 && stats.PlayedAudioBuffers > 0));
    }, cancellation);

    private string PreparationEvidence()
    {
        var stats = media.Statistics;
        bool hasAudio = media.Tracks.Any(t => t.TrackType == TrackType.Audio);
        string audioHint = hasAudio && stats.PlayedAudioBuffers == 0
            ? " 오디오 출력 버퍼가 준비되지 않았습니다. Windows 재생 장치 연결/활성 상태를 확인하세요."
            : "";
        return $"stage={preparationStage}; state={player.State}; time={player.Time}; length={player.Length}; " +
            $"seekable={player.IsSeekable}; canPause={player.CanPause}; vout={player.VoutCount}; " +
            $"decodedVideo={stats.DecodedVideo}; hasAudio={hasAudio}; decodedAudio={stats.DecodedAudio}; " +
            $"playedAudio={stats.PlayedAudioBuffers}; mute={player.Mute}; volume={player.Volume}." + audioHint;
    }

    private async Task RestorePositionAsync(long milliseconds, CancellationToken cancellation)
    {
        // Restore while hidden/silent. Never turn an exact-end position into a near-end threshold.
        long target = player.Length > 0 ? Math.Clamp(milliseconds, 0, player.Length) : milliseconds;
        // A freshly decoded start already satisfies the existing one-second restore tolerance.
        // Freeze and recheck it before skipping a redundant seek (which can time out on AVI).
        if (target == 0 && player.Time >= 0 && player.Time <= 1000)
        {
            player.SetPause(true);
            await WaitAsync(() => player.State == VLCState.Paused, cancellation);
            if (player.Time >= 0 && player.Time <= 1000) return;
            player.SetPause(false);
        }
        bool confirmingPause = false;
        try
        {
            await WaitAsync(() => player.IsSeekable, cancellation);
            target = player.Length > 0 ? Math.Clamp(milliseconds, 0, player.Length) : milliseconds;
            if (player.Length > 0 && milliseconds >= player.Length)
            {
                completedPosition = player.Length;
                target = 0;
            }
            var before = media.Statistics.DecodedVideo;
            await Task.Run(() => player.Time = target);
            await WaitAsync(() => media.Statistics.DecodedVideo > before &&
                Math.Abs((double)player.Time - target) <= 1000, cancellation);
            // A seek can reach its target but exhaust the stream before the pause takes effect.
            confirmingPause = true;
            preparationStage = "pause confirmation";
            player.SetPause(true);
            await WaitAsync(() => player.State == VLCState.Paused, cancellation);
        }
        catch (Exception ex) when ((!confirmingPause && ex is TimeoutException) ||
            (ex is InvalidOperationException && player.State == VLCState.Ended && (!confirmingPause || target > 0)))
        {
            cancellation.ThrowIfCancellationRequested();
            CheckFailure();
            logs.Enqueue($"Restore fallback to start: {ex.Message}");
            preparationStage = "restore fallback: restart from beginning";
            await Task.Run(player.Stop);
            cancellation.ThrowIfCancellationRequested();
            player.Mute = true;
            player.Volume = 0;
            int beforeRestart = media.Statistics.DecodedVideo;
            if (!await Task.Run(() => player.Play())) throw new InvalidOperationException("처음부터 준비 재시작 실패.");
            await WaitAsync(() => media.Statistics.DecodedVideo != beforeRestart, cancellation);
            await WaitForDecodedAsync(cancellation);
            // Only one restart. Failure to pause this time must fail preparation.
            preparationStage = "restore fallback: pause confirmation";
            player.SetPause(true);
            await WaitAsync(() => player.State == VLCState.Paused, cancellation);
        }
    }

    private async Task WaitAsync(Func<bool> predicate, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            CheckFailure();
            if (predicate()) return;
            if (player.State == VLCState.Ended) throw new InvalidOperationException("준비 완료 전에 영상이 끝났습니다.");
            if (watch.Elapsed > TimeSpan.FromSeconds(15)) throw new TimeoutException("영상 준비 응답 시간 초과.");
            await Task.Delay(25, cancellation);
        }
    }

    private void CheckFailure()
    {
        if (Volatile.Read(ref failed) != 0 || player.State == VLCState.Error)
            throw new InvalidOperationException("영상 엔진 오류. 진단은 Windows 검증 결과와 함께 확인하세요.");
    }

    public bool CanActivate(VideoOperation operation)
    {
        dispatcher.VerifyAccess();
        return !retiring && ready && visit is null && operation == Operation &&
            !preparationCancellation.IsCancellationRequested && Volatile.Read(ref failed) == 0 &&
            player.State == VLCState.Paused;
    }

    // Call after T11 has validated its generation and committed the previous visit.
    // This does not replace Media, move HWNDs, stop/reopen, or start another preparation.
    public void Activate(VideoVisit token, int volume, bool muted, UIElement? overlay = null)
    {
        dispatcher.VerifyAccess();
        if (token.VisitId == Guid.Empty || !CanActivate(token.Operation))
            throw new InvalidOperationException("만료되었거나 준비되지 않은 영상입니다.");
        visit = token;
        ready = false;
        view.Content = overlay;
        desiredVolume = Math.Clamp(volume, 0, 100);
        desiredMuted = muted;
        if (!RestoredCompleted)
        {
            view.Visibility = Visibility.Visible;
            ApplyAudio();
            player.SetPause(false);
        }
    }

    private void RequireVisit(VideoVisit token)
    {
        dispatcher.VerifyAccess();
        if (retiring || token != visit) throw new InvalidOperationException("현재 영상 방문 토큰이 아닙니다.");
    }

    public VideoSnapshot Snapshot(VideoVisit token)
    {
        RequireVisit(token);
        if (Volatile.Read(ref failed) == 0 && player.State != VLCState.Error && player.Time >= 0)
            lastValidPosition = player.Time;
        return new(token, PlaybackProgress.Video(completedPosition ?? lastValidPosition), Math.Max(0, player.Length),
            RestoredCompleted ? VLCState.Ended : player.State, RestoredCompleted || AudioUnavailable ? desiredVolume : player.Volume,
            privacyMuted ? desiredMuted : AudioUnavailable || RestoredCompleted || player.Mute, player.Rate, player.IsSeekable,
            Volatile.Read(ref failed) == 0 ? null : "현재 영상 재생 오류");
    }

    public string ActiveAudioDiagnostics(VideoVisit token)
    {
        RequireVisit(token);
        var stats = media.Statistics;
        string tracks = string.Join(", ", player.AudioTrackDescription.Select(t => $"{t.Id}:{t.Name}"));
        return $"captured UTC={DateTimeOffset.UtcNow:O}; file={System.IO.Path.GetFileName(Path)}; visit={token.VisitId}\n" +
            $"libVLC {NativeVersion}; HW requested={HardwareRequested}; phase=active\n" +
            $"state={player.State}; time={player.Time}; AudioUnavailable={AudioUnavailable}; track={player.AudioTrack}; tracks=[{tracks}]\n" +
            $"desired volume/mute={desiredVolume}/{desiredMuted}; actual volume/mute={player.Volume}/{player.Mute}\n" +
            $"Ready decoded video/audio={PreparedVideoBlocks}/{PreparedAudioBlocks}; " +
            $"now decoded video/audio={stats.DecodedVideo}/{stats.DecodedAudio}; playedAudio={stats.PlayedAudioBuffers}\n" +
            "Audio log (bounded):\n" + string.Join('\n', audioLogs.ToArray()) +
            "\nRecent full log (bounded):\n" + string.Join('\n', logs.ToArray());
    }

    public PlaybackProgress CaptureProgress(VideoVisit token) => Snapshot(token).Progress;
    public void SetPaused(VideoVisit token, bool paused)
    {
        RequireVisit(token);
        if (RestoredCompleted) { if (!paused) Play(token); return; }
        player.SetPause(paused);
    }
    public void Play(VideoVisit token)
    {
        RequireVisit(token);
        if (RestoredCompleted)
        {
            completedPosition = null;
            view.Visibility = Visibility.Visible;
            ApplyAudio();
            player.SetPause(false);
        }
        else if (!player.Play()) throw new InvalidOperationException("재생 실패");
    }
    private void ApplyAudio()
    {
        player.Volume = AudioUnavailable ? 0 : desiredVolume;
        player.Mute = AudioUnavailable || privacyMuted || desiredMuted;
    }
    public bool Seek(VideoVisit token, long milliseconds)
    {
        RequireVisit(token);
        if (!player.IsSeekable) return false;
        long target = player.Length > 0 ? Math.Clamp(milliseconds, 0, player.Length) : Math.Max(0, milliseconds);
        if (RestoredCompleted && target == completedPosition) return true;
        player.Time = target;
        if (RestoredCompleted)
        {
            completedPosition = null;
            view.Visibility = Visibility.Visible;
            ApplyAudio();
        }
        return true;
    }
    public void SetVolume(VideoVisit token, int volume) { RequireVisit(token); desiredVolume = Math.Clamp(volume, 0, 100); if (!RestoredCompleted) ApplyAudio(); }
    public void SetMuted(VideoVisit token, bool muted) { RequireVisit(token); desiredMuted = muted; if (!RestoredCompleted) ApplyAudio(); }
    public bool SetRate(VideoVisit token, float rate) { RequireVisit(token); return player.SetRate(rate) == 0; }
    public TrackDescription[] AudioTracks(VideoVisit token) { RequireVisit(token); return player.AudioTrackDescription; }
    public TrackDescription[] SubtitleTracks(VideoVisit token) { RequireVisit(token); return player.SpuDescription; }
    public bool SetAudioTrack(VideoVisit token, int id) { RequireVisit(token); return !AudioUnavailable && player.SetAudioTrack(id); }
    public bool SetSubtitleTrack(VideoVisit token, int id) { RequireVisit(token); return player.SetSpu(id); }
    public int SelectedSubtitleTrack(VideoVisit token) { RequireVisit(token); return player.Spu; }
    internal (int Id, int Count, string? ExternalPath) SubtitleSelection(VideoVisit token)
    {
        int id = SelectedSubtitleTrack(token);
        int count = Math.Max(0, player.SpuCount);
        if (id >= 0)
        {
            foreach (var (path, loaded) in loadedExternalSubtitles)
                if (loaded.TrackId == id) return (id, count, path);
        }
        return (id, count, null);
    }

    internal Task<bool> SetSubtitleTrackAsync(VideoVisit token, int id) =>
        OwnIo(() => SelectSubtitleCoreAsync(token, id));

    private async Task<bool> SelectSubtitleCoreAsync(VideoVisit token, int id)
    {
        RequireVisit(token);
        if (player.Spu == id) return true;
        if (!player.SetSpu(id)) return false;

        // libVLC discards the current cue on deselection. Only re-read a cached
        // external track, without restarting playback or changing the saved end.
        var state = player.State;
        if (id < 0 || RestoredCompleted || !player.IsSeekable || state is not (VLCState.Playing or VLCState.Paused)
            || !loadedExternalSubtitles.Values.Any(track => track.TrackId == id)) return true;

        if (state == VLCState.Playing)
        {
            // At other playback rates libVLC 3 can jump or stall on a same-time seek.
            // At 1x use a fresh clock sample, never a stale position or an offset.
            if (player.Rate != 1f) return true;
            var tick = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Advanced(object? sender, MediaPlayerTimeChangedEventArgs e) => tick.TrySetResult();
            player.TimeChanged += Advanced;
            try { await Task.WhenAny(tick.Task, Task.Delay(600)); }
            finally { player.TimeChanged -= Advanced; }
            RequireVisit(token);
            if (ioClosing || !tick.Task.IsCompleted) return player.Spu == id;
        }
        await NativeAsync("subtitle", () =>
        {
            if (player.Spu == id && player.IsSeekable && player.State == state
                && (state == VLCState.Paused || player.Rate == 1f))
            {
                long time = player.Time;
                if (time >= 0 && time < player.Length) player.Time = time;
            }
            return true;
        });
        RequireVisit(token);
        return player.Spu == id;
    }

    public bool DisableSubtitles(VideoVisit token)
    {
        RequireVisit(token);
        return player.Spu < 0 || player.SetSpu(-1);
    }

    // Register before IO starts. Disposal waits for the full load including late-result cleanup.
    private Task<T> OwnIo<T>(Func<Task<T>> action)
    {
        dispatcher.VerifyAccess();
        if (retiring || ioClosing) throw new InvalidOperationException("미디어 종료/해제 중입니다.");
        if (ownedIo.Count != 0) throw new InvalidOperationException("미디어 IO 처리 중입니다.");
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        ownedIo.Add(completion.Task);
        _ = Run();
        return completion.Task;
        async Task Run()
        {
            try { completion.SetResult(await action()); }
            catch (Exception ex) { completion.SetException(ex); }
            finally { ownedIo.Remove(completion.Task); }
        }
    }

    public Task PlayAsync(VideoVisit token) => OwnIo(async () =>
    {
        RequireVisit(token);
        if (RestoredCompleted)
        {
            completedPosition = null;
            view.Visibility = Visibility.Visible;
            ApplyAudio();
            player.SetPause(false);
        }
        else if (!await NativeAsync("play", () => player.Play())) throw new InvalidOperationException("재생 실패");
        RequireVisit(token);
        return true;
    });

    public Task<bool> SeekAsync(VideoVisit token, long milliseconds) => OwnIo(async () =>
    {
        RequireVisit(token);
        if (!player.IsSeekable) return false;
        long target = player.Length > 0 ? Math.Clamp(milliseconds, 0, player.Length) : Math.Max(0, milliseconds);
        // The decoder is already paused at the beginning for explicit replay. Keep the
        // logical completed position without moving that prepared decoder back to the end.
        if (RestoredCompleted && target == completedPosition) return true;
        await NativeAsync("seek", () => { player.Time = target; return true; });
        RequireVisit(token);
        if (RestoredCompleted && target != completedPosition)
        { completedPosition = null; view.Visibility = Visibility.Visible; ApplyAudio(); }
        return true;
    });

    public Task<ExternalSubtitleApplyResult> LoadExternalSubtitleAsync(VideoVisit token, string path) =>
        OwnIo(() => LoadSubtitleCoreAsync(token, path));
    private async Task<ExternalSubtitleApplyResult> LoadSubtitleCoreAsync(VideoVisit token, string path)
    {
        RequireVisit(token);
        string fullPath;
        try
        {
            fullPath = (await Task.Run(() => ExternalSubtitleService.FromManualPath(path))).Path;
            RequireVisit(token);
            if (ioClosing) return new(false, "종료 중 자막 읽기를 시작하지 않습니다.", fullPath, null, null, null);
        }
        catch (Exception ex) { return new(false, ex.Message, path, null, null, null); }

        if (loadedExternalSubtitles.TryGetValue(fullPath, out LoadedExternalSubtitle? loaded))
        {
            bool selected = await SelectSubtitleCoreAsync(token, loaded.TrackId);
            return new(selected, selected ? null : "이미 불러온 외부 자막을 다시 선택하지 못했습니다.",
                fullPath, loaded.EncodingName, loaded.TrackId, loaded.TemporaryPath);
        }

        PreparedExternalSubtitle source;
        try { source = await Task.Run(() => ExternalSubtitleService.PrepareForLoad(fullPath)); }
        catch (Exception ex) { return new(false, $"자막 인코딩/읽기 실패: {ex.Message}", fullPath, null, null, null); }

        try
        {
            RequireVisit(token);
            if (ioClosing) throw new InvalidOperationException("종료 중 자막 적용을 시작하지 않습니다.");
        }
        catch
        {
            if (source.IsTemporary) await Task.Run(() => ExternalSubtitleService.DeleteTemporary(source));
            throw;
        }

        int previousSpu = player.Spu;
        var previousTrackIds = player.SpuDescription.Select(track => track.Id).ToHashSet();
        string uri = new Uri(source.LoadPath).AbsoluteUri;
        // A converted temporary file is owned until Stop/Dispose, even if AddSlave returns late.
        if (source.IsTemporary) temporarySubtitleFiles.Add(source.LoadPath);
        if (!await NativeAsync("subtitle", () => player.AddSlave(MediaSlaveType.Subtitle, uri, true)))
        {
            if (source.IsTemporary) await Task.Run(() => ExternalSubtitleService.DeleteTemporary(source));
            return new(false, "LibVLC가 외부 자막 추가를 거부했습니다.", fullPath, source.EncodingName, null, null);
        }

        RequireVisit(token);
        int trackId = -1;
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(3))
        {
            RequireVisit(token);
            int selected = player.Spu;
            int[] addedTrackIds = player.SpuDescription
                .Select(track => track.Id)
                .Where(id => id >= 0 && !previousTrackIds.Contains(id))
                .ToArray();
            if (addedTrackIds.Length > 0)
            {
                trackId = addedTrackIds.Contains(selected) ? selected : addedTrackIds[0];
                if (player.Spu != trackId && !player.SetSpu(trackId))
                    return new(false, "외부 자막 트랙은 추가됐지만 선택하지 못했습니다.", fullPath,
                        source.EncodingName, trackId, source.IsTemporary ? source.LoadPath : null);
                break;
            }
            if (selected >= 0 && selected != previousSpu)
            {
                trackId = selected;
                break;
            }
            await Task.Delay(25);
        }

        if (trackId < 0)
        {
            logs.Enqueue($"External subtitle accepted but track was not observable: {System.IO.Path.GetFileName(fullPath)}");
            return new(false, "외부 자막을 추가했지만 선택 가능한 트랙을 확인하지 못했습니다.", fullPath,
                source.EncodingName, null, source.IsTemporary ? source.LoadPath : null);
        }

        loadedExternalSubtitles[fullPath] = new(trackId, source.EncodingName, source.IsTemporary ? source.LoadPath : null);
        return new(true, null, fullPath, source.EncodingName, trackId, source.IsTemporary ? source.LoadPath : null);
    }

    public Task StopAsync(VideoVisit token) => OwnIo(async () =>
    {
        RequireVisit(token);
        // Caller must serialize commands until completion. Polling/native access is suspended.
        if (RestoredCompleted) return true;
        player.Mute = true;
        await NativeAsync("stop", () => { player.Stop(); return true; });
        return true;
        // Stop does not end the visit. The validation host reapplies desired volume/mute on Play.
    });

    public ValueTask DisposeAsync()
    {
        dispatcher.VerifyAccess();
        return new ValueTask(disposal ??= ReleaseAsync());
    }

    private async Task ReleaseAsync()
    {
        retiring = true;
        ready = false;
        view.Visibility = Visibility.Hidden;
        view.Content = null;
        player.Mute = true;
        player.Volume = 0;
        // Hide/mute immediately; retain HWND/native ownership through actual late cleanup.
        try { await WhenIdleAsync(); } catch { /* Caller observes the IO result; release still drains. */ }
        visit = null;
        player.EncounteredError -= errorHandler;
        // Stop must finish while the bound HWND still exists. No UI/native callbacks block on it.
        await Task.Run(player.Stop);
        view.MediaPlayer = null;
        parent.Children.Remove(view);
        view.Dispose();
        engine.Log -= logHandler;
        await Task.Run(() => { player.Dispose(); media.Dispose(); engine.Dispose(); });

        string[] temporaryFiles = temporarySubtitleFiles.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        live.Remove(this);
        temporarySubtitleFiles.Clear();
        loadedExternalSubtitles.Clear();
        await Task.Run(() =>
        {
            foreach (string temporaryFile in temporaryFiles)
            {
                try
                {
                    if (File.Exists(temporaryFile)) File.Delete(temporaryFile);
                }
                catch (Exception ex)
                {
                    logs.Enqueue($"Temporary subtitle cleanup failed: {temporaryFile}: {ex.Message}");
                }
            }
        });
    }
}
