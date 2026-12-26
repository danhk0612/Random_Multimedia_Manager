using System.IO;
using System.Windows;
using System.Windows.Controls;
using LibVLCSharp.Shared;
using RandomMultimediaManager.App.Video;
using RandomMultimediaManager.Core;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var surface = new Grid();
        var window = new Window { Title = "T09 native lifecycle probe", Content = surface, Width = 640, Height = 400 };
        window.Loaded += async (_, _) =>
        {
            int code = 0;
            try
            {
                if (args is ["--b2"]) await MeasureRuntimeAsync(surface);
                else if (args is ["--h264"] or ["--h264", _])
                    await CheckH264ReleaseAsync(surface, args.Length == 2 ? args[1]
                        : Path.Combine(AppContext.BaseDirectory, "Fixtures", "silent.mp4"));
                else await RunAsync(surface, args);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            finally
            {
                await PreparedVideo.ShutdownRuntimeAsync();
                window.Close();
                app.Shutdown(code);
            }
        };
        return app.Run(window);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS {message}");
    }

    private static async Task MeasureRuntimeAsync(Grid surface)
    {
        // Optional repeated-open probe. Process counts are observations, not portable pass thresholds.
        string copy = Path.Combine(Path.GetTempPath(), $"rmm-b2-{Guid.NewGuid():N}.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Fixtures", "silent.mp4"), copy);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        void Sample(string stage)
        {
            process.Refresh();
            Console.WriteLine($"B2 {stage} handles={process.HandleCount} privateBytes={process.PrivateMemorySize64} threads={process.Threads.Count}");
        }
        try
        {
            var session = Guid.NewGuid();
            var item = Guid.NewGuid();
            Sample("cold");
            for (int i = 1; i <= 100; i++)
            {
                var operation = new VideoOperation(session, Guid.NewGuid(), item);
                var result = await PreparedVideo.PrepareAsync(surface, operation, copy,
                    PlaybackProgress.Video(i % 2 == 0 ? 5999 : 0), true, CancellationToken.None);
                await using (var video = result.Video ?? throw new InvalidOperationException($"B2 {i}: {result.Error}"))
                {
                    video.Activate(new VideoVisit(operation, Guid.NewGuid()), 0, true);
                    await Task.Delay(120);
                }
                if (surface.Children.Count != 0) throw new InvalidOperationException($"B2 {i}: retained video surface");
                using (File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                if (i == 1 || i % 5 == 0)
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                    await Task.Delay(100);
                    Sample(i.ToString());
                }
            }
            await PreparedVideo.ShutdownRuntimeAsync();
            await Task.Delay(1800);
            Sample("released");
            Console.WriteLine("PASS B2 100 video activations, removals and exclusive opens");
        }
        finally { File.Delete(copy); }
    }

    private static async Task CheckH264ReleaseAsync(Grid surface, string source)
    {
        // Reproduce the paused hand-off when switching files or returning to the library.
        const int repetitions = 64;
        string copy = Path.Combine(Path.GetTempPath(), $"rmm-h264-{Guid.NewGuid():N}.mp4");
        File.Copy(source, copy);
        try
        {
            var session = Guid.NewGuid();
            var item = Guid.NewGuid();
            int accelerated = 0;
            for (int i = 1; i <= repetitions; i++)
            {
                var operation = new VideoOperation(session, Guid.NewGuid(), item);
                var result = await PreparedVideo.PrepareAsync(surface, operation, copy,
                    PlaybackProgress.Video(0), true, CancellationToken.None);
                var video = result.Video ?? throw new InvalidOperationException($"H.264 {i}: {result.Error}");
                await using (video)
                {
                    var visit = new VideoVisit(operation, Guid.NewGuid());
                    video.Activate(visit, 0, true);
                    long start = video.CaptureProgress(visit).VideoPositionMs!.Value;
                    await Task.Delay(1100);
                    var snapshot = video.Snapshot(visit);
                    if (snapshot.State != VLCState.Playing || snapshot.Error != null || !video.AppMuted ||
                        video.PreparedVideoBlocks == 0 ||
                        snapshot.Progress.VideoPositionMs is not long now || now <= start + 250)
                        throw new InvalidOperationException($"H.264 {i}: expected muted playback and clock progress");
                    if (video.Diagnostics.Any(line => line.Contains("Using D3D11VA", StringComparison.OrdinalIgnoreCase)))
                        accelerated++;
                    video.SetPaused(visit, true);
                    video.SetMuted(visit, true);
                }
                var failure = video.Diagnostics.FirstOrDefault(line =>
                    line.Contains("hardware acceleration picture allocation failed", StringComparison.OrdinalIgnoreCase));
                if (failure != null) throw new InvalidOperationException($"H.264 {i}: {failure}");
                if (surface.Children.Count != 0) throw new InvalidOperationException($"H.264 {i}: retained video surface");
                using (File.Open(copy, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                if (i % 8 == 0) Console.WriteLine($"H.264 {i} paused releases, D3D11VA observed {accelerated}");
            }
            Console.WriteLine($"PASS H.264 {repetitions} paused releases, D3D11VA observed {accelerated}/{repetitions}");
            if (accelerated == 0) Console.WriteLine("SKIP D3D11VA-specific verification: no hardware evidence");
        }
        finally { File.Delete(copy); }
    }

    private static async Task RunAsync(Grid surface, string[] args)
    {
        string[] sources = args.Length == 0
            ? [Path.Combine(AppContext.BaseDirectory, "Fixtures", "silent.mp4"), Path.Combine(AppContext.BaseDirectory, "Fixtures", "silent.mkv"),
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "audio.mp4"),
                Path.Combine(AppContext.BaseDirectory, "Fixtures", "ac3.avi")]
            : args;
        string temporary = Path.Combine(Path.GetTempPath(), "rmm-t09-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        var session = Guid.NewGuid();
        VideoOperation Operation() => new(session, Guid.NewGuid(), Guid.NewGuid());
        PreparedVideo? current = null;
        PreparedVideo? candidate = null;
        try
        {
            foreach (string source in sources)
            {
                string copy = Path.Combine(temporary, Guid.NewGuid() + Path.GetExtension(source));
                Console.WriteLine($"{DateTimeOffset.Now:O} Copying {Path.GetExtension(source)} test copy (playback stays muted).");
                await Task.Run(() => File.Copy(source, copy));
                Console.WriteLine($"{DateTimeOffset.Now:O} Copy complete.");
                for (int iteration = 0; iteration < 3; iteration++)
                {
                    Console.WriteLine($"{DateTimeOffset.Now:O} {Path.GetExtension(source)} iteration {iteration + 1}/3");
                    var token = Operation();
                    var result = await PreparedVideo.PrepareAsync(surface, token, copy, PlaybackProgress.Video(iteration * 1000), false, CancellationToken.None);
                    Check(result.Status == VideoPreparationStatus.Ready && result.Video is not null, $"Ready {Path.GetExtension(copy)}: {result.Error}");
                    current = result.Video!;
                    Console.WriteLine($"AudioUnavailable={current.AudioUnavailable}; notice={current.Notice}");
                    Console.WriteLine($"Native {current.NativeVersion}; decoded={current.PreparedVideoBlocks}/{current.PreparedAudioBlocks}");
                    Check(!current.CanActivate(Operation()), "wrong operation cannot activate");
                    var visit = new VideoVisit(token, Guid.NewGuid());
                    current.Activate(visit, 50, true);
                    Check(Math.Abs(current.Snapshot(visit).Progress.VideoPositionMs!.Value - iteration * 1000) <= 1000,
                        "prepared resume position within 1 second");
                    await Task.Delay(250);
                    Check(current.Snapshot(visit).Visit == visit, "active visit identity");
                    Console.WriteLine(current.ActiveAudioDiagnostics(visit));
                    Check(current.Seek(visit, 1000), "local seek accepted");
                    current.SetPaused(visit, true);
                    await Task.Delay(100);
                    var before = current.Snapshot(visit);
                    bool staleRejected = false;
                    try { current.SetMuted(visit with { VisitId = Guid.NewGuid() }, false); }
                    catch (InvalidOperationException) { staleRejected = true; }
                    Check(staleRejected && current.Snapshot(visit).Muted == before.Muted, "stale visit cannot unmute current");

                    var failure = await PreparedVideo.PrepareAsync(surface, Operation(), Path.Combine(temporary, "absent.mp4"), null, false, CancellationToken.None);
                    Check(failure.Status == VideoPreparationStatus.Failed, "missing file fails preparation");
                    string broken = Path.Combine(temporary, "broken.mp4");
                    File.WriteAllText(broken, "not a video");
                    failure = await PreparedVideo.PrepareAsync(surface, Operation(), broken, null, false, CancellationToken.None);
                    Check(failure.Status == VideoPreparationStatus.Failed, "corrupt file fails preparation");
                    File.Delete(broken);
                    Check(current.Snapshot(visit).Visit == before.Visit && current.Snapshot(visit).Muted == before.Muted,
                        "failed candidate preserves current identity and mute");

                    using var cancelled = new CancellationTokenSource();
                    var preparing = PreparedVideo.PrepareAsync(surface, Operation(), copy, null, false, cancelled.Token);
                    cancelled.Cancel();
                    var cancelledResult = await preparing;
                    Check(cancelledResult.Status == VideoPreparationStatus.Cancelled && cancelledResult.Video is null, "cancel owns and releases late result");
                    Check(current.Snapshot(visit).Visit == visit, "late completion preserves current visit");

                    var secondToken = Operation();
                    using var readyCancellation = new CancellationTokenSource();
                    var second = await PreparedVideo.PrepareAsync(surface, secondToken, copy, null, false, readyCancellation.Token);
                    Check(second.Status == VideoPreparationStatus.Ready, $"two decoders coexist: {second.Error}");
                    candidate = second.Video!;
                    Check(current.Snapshot(visit).Muted == before.Muted && current.Snapshot(visit).State == VLCState.Paused,
                        "candidate does not change current playback/mute");
                    readyCancellation.Cancel();
                    Check(!candidate.CanActivate(secondToken), "cancelled Ready cannot activate");
                    await candidate.DisposeAsync();
                    candidate = null;
                    Check(current.SetRate(visit, 1.5f), "rate accepted (actual speed needs observation)");
                    if (!current.AudioUnavailable && current.AudioTracks(visit).Any(t => t.Id >= 0))
                    {
                        current.SetVolume(visit, 35);
                        Check(current.Snapshot(visit).Volume == 35, "volume roundtrip");
                    }
                    if (current.AudioUnavailable)
                    {
                        current.SetMuted(visit, false);
                        current.SetVolume(visit, 80);
                        Check(current.Snapshot(visit).Muted && !current.SetAudioTrack(visit, 0) && current.Notice is not null,
                            "no endpoint stays video-only until reopen");
                    }
                    Console.WriteLine($"Tracks audio={current.AudioTracks(visit).Length}, subtitle={current.SubtitleTracks(visit).Length}");
                    await current.StopAsync(visit);
                    current.Play(visit);
                    current.SetMuted(visit, true);
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (current.Snapshot(visit).State != VLCState.Playing && DateTime.UtcNow < deadline)
                        await Task.Delay(25);
                    Check(current.Snapshot(visit).State == VLCState.Playing, "play after stop retains visit");
                    if (iteration == 2)
                    {
                        long duration = current.Snapshot(visit).DurationMs;
                        if (duration > 1000 && Path.GetFileName(source) == "silent.mp4")
                        {
                            foreach (long remaining in new long[] { 1, 115, 250 })
                            {
                                // Exercise a seek inside the last second, distinct from the exact end below.
                                var nearToken = Operation();
                                var near = await PreparedVideo.PrepareAsync(surface, nearToken, copy,
                                    PlaybackProgress.Video(duration - remaining), true, CancellationToken.None);
                                candidate = near.Video;
                                Check(near.Status == VideoPreparationStatus.Ready && candidate is not null &&
                                    candidate.CanActivate(nearToken) && !candidate.RestoredCompleted,
                                    $"near-end restore ({remaining} ms left) Ready without marking completed: {near.Error}");
                                await candidate!.DisposeAsync();
                                candidate = null;
                            }
                        }
                        var boundaryToken = Operation();
                        var boundary = await PreparedVideo.PrepareAsync(surface, boundaryToken, copy,
                            PlaybackProgress.Video(duration), false, CancellationToken.None);
                        Check(boundary.Status == VideoPreparationStatus.Ready && boundary.Video is not null,
                            $"end boundary Ready: {boundary.Error}");
                        candidate = boundary.Video!;
                        var endVisit = new VideoVisit(boundaryToken, Guid.NewGuid());
                        candidate.Activate(endVisit, 50, true);
                        await Task.Delay(250);
                        Check(candidate.Snapshot(endVisit).State == VLCState.Ended &&
                            candidate.CaptureProgress(endVisit).VideoPositionMs == duration,
                            "end position retained without auto replay");
                        candidate.SetPaused(endVisit, true);
                        await candidate.StopAsync(endVisit);
                        Check(candidate.CaptureProgress(endVisit).VideoPositionMs == duration,
                            "pause and stop retain restored end");
                        bool rejected = false;
                        try { candidate.Play(endVisit with { VisitId = Guid.NewGuid() }); }
                        catch (InvalidOperationException) { rejected = true; }
                        Check(rejected && candidate.RestoredCompleted, "stale visit cannot restart completed video");
                        int nativeSeeks = 0;
                        typeof(PreparedVideo).GetProperty("BeforeIo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .SetValue(candidate, (Func<string, Task>)(name => { if (name == "seek") nativeSeeks++; return Task.CompletedTask; }));
                        Check(await candidate.SeekAsync(endVisit, duration), "async same completed position accepted");
                        Check(nativeSeeks == 0 && candidate.RestoredCompleted && candidate.CaptureProgress(endVisit).VideoPositionMs == duration,
                            "async same completed position emits zero native seeks and retains progress");
                        await candidate.PlayAsync(endVisit);
                        await Task.Delay(250);
                        Check(candidate.Snapshot(endVisit).State == VLCState.Playing &&
                            candidate.CaptureProgress(endVisit).VideoPositionMs < 1500,
                            "explicit replay starts from beginning with same visit");
                        await candidate.DisposeAsync();
                        candidate = null;
                        var otherToken = Operation();
                        var other = await PreparedVideo.PrepareAsync(surface, otherToken, copy,
                            PlaybackProgress.Video(duration), false, CancellationToken.None);
                        Check(other.Status == VideoPreparationStatus.Ready, "different-position completed restore Ready");
                        candidate = other.Video!;
                        var otherVisit = new VideoVisit(otherToken, Guid.NewGuid());
                        candidate.Activate(otherVisit, 50, false);
                        nativeSeeks = 0;
                        typeof(PreparedVideo).GetProperty("BeforeIo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                            .SetValue(candidate, (Func<string, Task>)(name => { if (name == "seek") nativeSeeks++; return Task.CompletedTask; }));
                        PreparedVideo.SetPrivacyMuted(true);
                        Check(await candidate.SeekAsync(otherVisit, 1000) && nativeSeeks == 1 && !candidate.RestoredCompleted,
                            "async different completed position performs one native seek and clears completed state");
                        Check(PreparedVideo.PrivacyMuted && candidate.Snapshot(otherVisit).Visit == otherVisit,
                            "different-position seek preserves privacy mute intent and visit");
                        PreparedVideo.SetPrivacyMuted(false);
                        await candidate.DisposeAsync();
                        candidate = null;
                    }
                    await current.DisposeAsync();
                    await current.DisposeAsync();
                    current = null;
                    using (new FileStream(copy, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    Check(surface.Children.Count == 0, "all WPF views removed");
                    string moved = copy + ".moved";
                    File.Move(copy, moved);
                    File.Move(moved, copy);
                    Console.WriteLine("PASS released test copy can be exclusively opened and moved");
                }
                File.Delete(copy);
                Check(!File.Exists(copy), "released test copy deleted");
            }
        }
        finally
        {
            if (candidate is not null) await candidate.DisposeAsync();
            if (current is not null) await current.DisposeAsync();
            // This uniquely created directory contains only copies and generated corrupt fixtures.
            await Task.Run(() => Directory.Delete(temporary, true));
        }
        Console.WriteLine("Native probe complete. No audible-output, overlay, fullscreen or GPU success claim.");
    }
}
