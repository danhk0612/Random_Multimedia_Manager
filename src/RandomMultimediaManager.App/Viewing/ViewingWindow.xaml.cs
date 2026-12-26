using System.ComponentModel;
using RandomMultimediaManager.App.Deletion;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.Shared.Structures;
using Microsoft.Win32;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Views;
using RandomMultimediaManager.App.Video;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Viewing;

public partial class ViewingWindow : Window
{
    private readonly LibraryDatabase database;
    private readonly WindowsPath? randomFolder;
    private readonly DeletionService? deletions;
    public SessionCoordinator Coordinator { get; }
    public ViewingMedia? Current { get; private set; }
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer fullscreenControlsTimer;
    private Task command = Task.CompletedTask;
    private Task<bool>? closeTask;
    private bool exitRequested, closeAfterRetry;
    private bool applicationClosing;
    private readonly ViewingAccess? viewingAccess;
    private Window? libraryDialog;
    private LibraryBrowserViewModel? libraryBrowser;
    public string? CloseError { get; private set; }
    private bool busy, allowClose, closing, seeking, refreshing, fullscreen, fullscreenControlsVisible = true;
    private bool updatingPosition;
    private int exclusionDays;
    private long? excludedUntil;
    private Point lastFullscreenPointer;
    private bool imeComposing;
    private int modalInputDepth;
    private DateTime lastCheckpoint = DateTime.UtcNow;
    private PlaybackProgress? saved;
    private SessionToken? savedToken;
    private WindowState previousState;

    public ViewingWindow(LibraryDatabase database, DeletionService? deletions = null, Guid? initialManualItemId = null,
        ViewingAccess? access = null, IReadOnlyCollection<Guid>? initialCategoryIds = null)
        : this(database, deletions, initialManualItemId, access, initialCategoryIds, null) { }

    internal ViewingWindow(LibraryDatabase database, DeletionService? deletions, Guid? initialManualItemId,
        ViewingAccess? access, IReadOnlyCollection<Guid>? initialCategoryIds, WindowsPath? folder)
    {
        if (folder is not null && initialCategoryIds is null)
            throw new ArgumentException("폴더 감상에는 등록된 분류가 필요합니다.");
        randomFolder = folder;
        if (initialManualItemId.HasValue && initialCategoryIds is not null)
            throw new ArgumentException("수동 열기와 랜덤 감상을 동시에 시작할 수 없습니다.");
        var requested = initialCategoryIds?.ToHashSet();
        this.database = database;
        viewingAccess = access;
        this.deletions = deletions;
        InitializeComponent();
        if (randomFolder is not null)
        {
            FolderScope.Visibility = Visibility.Visible;
            FolderScope.Text = $"랜덤 범위  ·  {randomFolder.Path}";
            FolderScope.ToolTip = randomFolder.Path;
        }
        Options.IsChecked = initialManualItemId is null && requested is null;
        Coordinator = new(database, new ViewingMediaPreparer(VideoSurface, OnMediaActivated, Released), access: access);
        fullscreenControlsTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        { Interval = TimeSpan.FromSeconds(3) };
        fullscreenControlsTimer.Tick += (_, _) => HideFullscreenControls();
        TextCompositionManager.AddPreviewTextInputStartHandler(this, CompositionStarted);
        TextCompositionManager.AddTextInputHandler(this, CompositionCompleted);
        Keyboard.AddLostKeyboardFocusHandler(this, (_, _) => imeComposing = false);
        Deactivated += (_, _) => imeComposing = false;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
            async (_, _) => await Tick(), Dispatcher);
        Loaded += LoadInitialSelection;
        async void LoadInitialSelection(object sender, RoutedEventArgs e)
        {
            Loaded -= LoadInitialSelection;
            bool hiddenAtLoad = PreparedVideo.PrivacyMuted;
            await Run(async () =>
            {
                var settings = await Task.Run(database.GetSettings);
                var active = (await Task.Run(() => randomFolder is null
                    ? database.GetCategories() : database.GetFolderCategories(randomFolder))).Where(c => c.IsEnabled).ToArray();
                Categories.ItemsSource = active;
                exclusionDays = settings.HistoryExclusionDays;
                Days.Text = exclusionDays.ToString();
                ResumeModeBox.SelectedIndex = settings.ResumeMode == ResumeMode.Resume ? 0 : 1;
                if (initialManualItemId is null && requested is null)
                {
                    Status.Text = active.Length == 0
                        ? "감상할 분류가 없습니다. 관리 화면에서 폴더를 등록하거나 분류를 활성화하세요."
                        : "분류를 선택해 랜덤 감상을 시작하거나 라이브러리에서 파일을 여세요.";
                    return;
                }
                if (closing || exitRequested || applicationClosing) return;
                if (hiddenAtLoad || PreparedVideo.PrivacyMuted)
                {
                    Status.Text = "숨김 상태에서 감상 시작을 취소했습니다. 복원 후 다시 선택하세요.";
                    return;
                }
                if (initialManualItemId is { } itemId)
                {
                    await Navigate(() => Coordinator.OpenManualAsync(Guid.NewGuid(), itemId));
                    return;
                }
                if (requested is null) return;
                var selected = active.Where(c => requested.Contains(c.Id)).ToArray();
                if (selected.Length == 0 || selected.Length != requested.Count)
                {
                    Status.Text = "감상할 수 없는 분류가 있습니다. 활성 분류를 다시 선택하세요.";
                    return;
                }
                foreach (var category in selected) Categories.SelectedItems.Add(category);
                await Navigate(() => StartSelectedAsync(requested));
            }, whileHidden: true);
        }
        Closed += (_, _) => { timer.Stop(); fullscreenControlsTimer.Stop(); };
        timer.Start();
    }

    private void OnMediaActivated(ViewingMedia media)
    {
        Current = media;
        media.Video?.SetExitRequested(applicationClosing || closing || exitRequested);
        ComicSurface.Content = media.ComicContent;
        ApplyFullscreenControlsVisibility();
        Volume.Value = 70; Muted.IsChecked = false; Rate.SelectedIndex = 1;
        saved = null; savedToken = null;
        ExternalSubtitles.ItemsSource = null; AudioTracks.ItemsSource = null; SubtitleTracks.ItemsSource = null;
        Favorite.IsChecked = media.Item.IsFavorite;
        Excluded.IsChecked = media.Item.IsRandomExcluded;
        excludedUntil = null;
        FileTitle.Text = Path.GetFileName(media.Item.Path);
        FileTitle.ToolTip = media.Item.Path;
        Title = $"감상 — {FileTitle.Text}";
        TimeText.Text = string.Empty;
    }
    private void Released(ViewingMedia media)
    {
        if (!ReferenceEquals(Current, media)) return;
        Current = null; ComicSurface.Content = null;
        FileTitle.Text = "감상할 파일을 선택하세요";
        FileTitle.ToolTip = null;
        Title = "랜덤 감상";
        Favorite.IsChecked = Suppressed.IsChecked = Excluded.IsChecked = false;
        excludedUntil = null;
        ApplyFullscreenControlsVisibility();
    }
    internal bool ReturnRequested { get; private set; }

    private async void ReturnToLibrary(object sender, RoutedEventArgs e)
    {
        ReturnRequested = true;
        // A failed visit save keeps the pending close. Retry must return to the
        // manager even if this was the only window visible at launch.
        if (!await RequestCloseAsync() && !closeAfterRetry) ReturnRequested = false;
    }

    internal void ShowLaunchWarning(string message)
    {
        LaunchWarning.Text = message;
        LaunchWarning.ToolTip = message;
        LaunchWarning.Visibility = Visibility.Visible;
    }

    private void ShowStatus(string message, string? detail = null)
    {
        if (detail is null && (message.Length > 110 || message.Contains('\n')))
        {
            detail = message;
            string first = message.Split('\n', 2)[0].Trim();
            message = first.Length is > 0 and <= 110 ? first : "요청을 처리하지 못했습니다. 상세 내용을 확인하세요.";
        }
        ShowDetail.IsChecked = false;
        Detail.ScrollToHome();
        Detail.Text = detail ?? string.Empty;
        ShowDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        Status.Text = message;
    }

    private void Controls()
    {
        DeleteButton.IsEnabled = !applicationClosing && !busy && !closing && !exitRequested && Current is not null && deletions is not null
            && !database.IsDeletionBlocked(Current.Item.PathKey);
        RecoveryButton.IsEnabled = !busy && !closing && !exitRequested && deletions?.Pending.Count > 0;
        bool failed = Coordinator.View.Phase == SessionPhase.SaveFailed;
        UpdatePeriodControl();
        Favorite.IsEnabled = Suppressed.IsEnabled = Excluded.IsEnabled = Current is not null;
        RecoveryButton.Visibility = deletions?.Pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        RetryButton.Visibility = ResumeButton.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
        if (!busy) CancelButton.Visibility = Visibility.Collapsed;
        if (failed && !fullscreenControlsVisible) ShowFullscreenControls();
        SessionControls.IsEnabled = SettingsControls.IsEnabled = !applicationClosing && !busy && !closing && !exitRequested && !failed;
        VideoControls.IsEnabled = !applicationClosing && !busy && !closing && !exitRequested && !failed;
        if (Current?.ComicContent is { } comic) comic.IsEnabled = !applicationClosing && !busy && !closing && !exitRequested && !failed;
        RetryButton.IsEnabled = ResumeButton.IsEnabled = !busy && !closing && !exitRequested && failed;
    }
    // Admission is synchronous; navigation never queues behind another command. A checkpoint
    // already admitted finishes before any transition can capture/commit a later position.
    private async Task Run(Func<Task> action, bool whileHidden = false, bool recovery = false)
    {
        if (busy || closing || exitRequested || (applicationClosing && !recovery) || (!whileHidden && PreparedVideo.PrivacyMuted)) return;
        busy = true; Controls();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        command = completion.Task; // Publish before a modal dialog can pump tray messages.
        async Task Execute()
        {
            try { if (Current is { } media) await media.WhenIdleAsync(); await action(); }
            catch (Exception ex) { ShowStatus(ex.Message); }
            finally { busy = false; Controls(); completion.SetResult(); }
        }
        await Execute();
    }
    private async Task Navigate(Func<Task<SessionResult>> action, bool recovery = false)
    {
        var before = Current;
        ShowStatus("감상할 파일을 준비하고 있습니다…");
        ShowFullscreenControls();
        // Let WPF render the pending state before entering native preparation calls.
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        if (closing || exitRequested || (applicationClosing && !recovery)) return;
        if (PreparedVideo.PrivacyMuted)
        {
            Status.Text = "숨김 중에는 감상을 열 수 없습니다.";
            return;
        }
        var navigation = action();
        UpdateCancelButton();
        var result = await navigation;
        CancelButton.Visibility = Visibility.Collapsed;
        string message = result.Status switch
        {
            SessionStatus.Completed => string.Empty,
            SessionStatus.NoOp => "이미 감상 중인 파일입니다.",
            SessionStatus.NoCandidates when randomFolder is not null => "이 폴더에 조건에 맞는 후보가 없습니다. 폴더 스캔과 랜덤 제외, 최근 감상 기간을 확인하세요.",
            SessionStatus.NoCandidates => "조건에 맞는 후보가 없습니다. 분류와 제외 기간을 확인하세요.",
            SessionStatus.NoPrevious => "이전 항목이 없습니다.",
            SessionStatus.SelectionRequired => "분류를 선택하세요.",
            SessionStatus.SaveFailed => "저장하지 못했습니다. 재시도하거나 저장 취소 후 감상으로 복귀하세요.",
            SessionStatus.CommitUnknown when deletions?.Pending.Count > 0 => "미해결 삭제가 있습니다. 삭제 복구를 확인하세요.",
            SessionStatus.CommitUnknown => "저장 결과를 확인할 수 없습니다. 현재 방문을 보존합니다. 재시도하세요.",
            SessionStatus.Cancelled => Current is null ? "준비를 취소했습니다." : "준비를 취소했습니다. 기존 감상을 유지합니다.",
            SessionStatus.SessionLimit => "세션 한도에 도달했습니다. 새 랜덤 감상을 시작하세요.",
            SessionStatus.Failed => "감상 요청을 처리하지 못했습니다.",
            _ => result.Status.ToString()
        };
        if (result.Status is SessionStatus.SaveFailed or SessionStatus.CommitUnknown)
            ShowStatus(message, result.Error);
        else
            ShowStatus(result.Error ?? message);
        if (Current is { } current)
        {
            await RefreshFlagsAsync(current);
            Suppressed.IsChecked = Coordinator.View.Pending?.SuppressHistory == true;
            if (!applicationClosing && !ReferenceEquals(before, current) && current.Video is not null)
            {
                if (!string.IsNullOrWhiteSpace(current.Video.Notice)) Status.Text = (Status.Text + "\n" + current.Video.Notice).Trim();
                if (current.Video.RestoredCompleted) Status.Text = (Status.Text + " 재생 완료 위치입니다. 재생을 누르면 처음부터 시작합니다.").Trim();
                try
                {
                    var candidates = await Task.Run(() => ExternalSubtitleService.Discover(current.Item.Path));
                    if (applicationClosing || closing || exitRequested || Current != current) return;
                    refreshing = true;
                    ExternalSubtitles.ItemsSource = candidates;
                    refreshing = false;
                    if (candidates.Count > 0) await Subtitle(candidates[0].Path);
                }
                catch (Exception ex) { ShowStatus("자막을 검색하지 못했습니다. 영상 재생은 유지합니다.", ex.Message); }
                RefreshTracks(this, new RoutedEventArgs());
            }
        }
    }
    private async void DeleteCurrent(object s, RoutedEventArgs e) => await Run(async () =>
    {
        if (Current is null || deletions is null) return;
        var dialog = new DeleteConfirmationWindow(Current.Item.Path) { Owner = this };
        bool? confirmed;
        modalInputDepth++;
        try { confirmed = dialog.ShowDialog(); }
        finally { modalInputDepth--; }
        if (confirmed != true || dialog.Selection is not { } mode || closing || exitRequested) return;
        ShowStatus("삭제 중… 결과와 저널 저장이 끝날 때까지 기다려 주세요.");
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        if (closing || exitRequested) return;
        var result = await Coordinator.DeleteCurrentAsync(Guid.NewGuid(), deletions, mode);
        ShowStatus(result.Error ?? "삭제 결과를 확인하세요.");
        if (Current is { } current) await RefreshFlagsAsync(current);
        Suppressed.IsChecked = Coordinator.View.Pending?.SuppressHistory == true;
        if (Current?.Video is { } video)
        {
            var snapshot = video.Snapshot(Current.VideoVisit);
            Volume.Value = snapshot.Volume; Muted.IsChecked = snapshot.Muted;
        }
    });
    private async void RecoverDeletion(object s, RoutedEventArgs e) => await Run(async () =>
    {
        if (deletions is null) return;
        modalInputDepth++;
        try { await DeletionDialogs.RecoverAsync(deletions, this, Coordinator); }
        finally { modalInputDepth--; }
        if (Current is { } current) await RefreshFlagsAsync(current);
        ShowStatus(deletions.Pending.Count == 0 ? "삭제 복구 처리를 완료했습니다." : "미해결 삭제 경로의 격리를 유지합니다.");
        Suppressed.IsChecked = Coordinator.View.Pending?.SuppressHistory == true;
    }, recovery: true);
    private Task<SessionResult> StartSelectedAsync(IEnumerable<Guid> ids)
        => randomFolder is null ? Coordinator.StartRandomAsync(Guid.NewGuid(), ids)
            : Coordinator.StartFolderAsync(Guid.NewGuid(), ids, randomFolder);

    private async void Start(object s, RoutedEventArgs e) => await Run(() =>
        Navigate(() => StartSelectedAsync(Categories.SelectedItems.Cast<Category>().Select(c => c.Id))));
    private async void BrowseLibrary(object s, RoutedEventArgs e) => await Run(async () =>
    {
        var viewModel = new LibraryBrowserViewModel(database);
        var browser = new LibraryBrowserView { DataContext = viewModel, Access = viewingAccess };
        var dialog = new Window
        {
            Title = "라이브러리에서 파일 선택",
            Owner = this,
            Content = browser,
            Width = 1000,
            Height = 680,
            MinWidth = 760,
            MinHeight = 480,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        Guid? selectedItemId = null;
        bool allowDialogClose = false;
        browser.ManualOpenRequested += id =>
        {
            if (closing || exitRequested) return;
            selectedItemId = id;
            dialog.Close();
        };
        dialog.Closing += async (_, args) =>
        {
            if (allowDialogClose) return;
            args.Cancel = true;
            viewModel.SetExitRequested(true);
            browser.IsEnabled = false;
            await viewModel.WaitForPendingReadsAsync();
            allowDialogClose = true;
            _ = dialog.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }), DispatcherPriority.Normal);
        };
        libraryDialog = dialog;
        libraryBrowser = viewModel;
        try
        {
            modalInputDepth++;
            try { dialog.ShowDialog(); }
            finally { modalInputDepth--; }
            await viewModel.WaitForPendingReadsAsync();
            if (selectedItemId is { } itemId && !closing && !exitRequested && !PreparedVideo.PrivacyMuted)
                await Navigate(() => Coordinator.OpenManualAsync(Guid.NewGuid(), itemId));
        }
        finally
        {
            viewModel.SetExitRequested(true);
            await viewModel.WaitForPendingReadsAsync();
            if (ReferenceEquals(libraryDialog, dialog)) libraryDialog = null;
            if (ReferenceEquals(libraryBrowser, viewModel)) libraryBrowser = null;
        }
    });
    private async void Next(object s, RoutedEventArgs e) => await Run(() => Navigate(() => Coordinator.NextAsync(Guid.NewGuid())));
    private async void Previous(object s, RoutedEventArgs e) => await Run(() => Navigate(() => Coordinator.PreviousAsync(Guid.NewGuid())));
    private void Cancel(object s, RoutedEventArgs e)
    { if (Coordinator.PreparingToken is { } t) Coordinator.CancelOpening(t.SessionId, t.OperationId); }
    private async void Retry(object s, RoutedEventArgs e)
    {
        await Run(() => Navigate(() => Coordinator.RetryAsync(Guid.NewGuid()), recovery: true), recovery: true);
        if (closeAfterRetry && !busy && !closing && !exitRequested
            && Coordinator.View.Phase != SessionPhase.SaveFailed && Coordinator.ReleaseError is null)
            await RequestCloseAsync();
    }
    private async void ResumeFailed(object s, RoutedEventArgs e) => await Run(async () =>
    {
        await Navigate(() => Coordinator.ResumeAfterSaveFailureAsync(Guid.NewGuid()), recovery: true);
        if (Coordinator.View.Phase == SessionPhase.Active)
        {
            closing = false;
            closeAfterRetry = false;
            ReturnRequested = false;
        }
    }, recovery: true);
    private async void SuppressedChanged(object s, RoutedEventArgs e) => await Run(async () =>
    {
        if (Current?.Token is { } t) await Navigate(() => Coordinator.SetSuppressedAsync(Guid.NewGuid(), t, Suppressed.IsChecked == true));
    });
    private void UpdatePeriodControl()
    {
        var end = excludedUntil;
        Period.IsChecked = end.HasValue;
        Period.IsEnabled = Current is not null && (end.HasValue || exclusionDays > 0);
        Period.Content = end.HasValue ? "기간 제외 중" : exclusionDays == 0 ? "기간 제외 꺼짐" : $"{exclusionDays}일간 랜덤 제외";
        Period.ToolTip = end is long until
            ? $"{DateTimeOffset.FromUnixTimeMilliseconds(until).ToLocalTime():yyyy-MM-dd HH:mm}까지 제외합니다. 체크를 풀면 바로 해제됩니다."
            : "최근 감상 제외 기간을 저장한 뒤 적용하세요. 감상 기록과 영구 제외는 유지됩니다.";
    }

    private async Task RefreshFlagsAsync(ViewingMedia media)
    {
        var (item, until) = await Task.Run(() => (database.GetSessionItem(media.Item.Id),
            database.GetTemporaryExclusion(media.Item.Id, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())));
        if (Current != media) return;
        Favorite.IsChecked = item.IsFavorite;
        Excluded.IsChecked = item.IsRandomExcluded;
        excludedUntil = until;
        UpdatePeriodControl();
    }

    private async void PeriodChanged(object sender, RoutedEventArgs e)
    {
        bool desired = Period.IsChecked == true;
        await Run(async () =>
        {
            if (Current is not { } media) return;
            try
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                long? until = await Task.Run(() => database.SetTemporaryExclusion(media.Item.Id, desired, now));
                ShowStatus(until is long end
                    ? $"{DateTimeOffset.FromUnixTimeMilliseconds(end).ToLocalTime():yyyy-MM-dd HH:mm}까지 이 분류의 랜덤 감상에서 제외했습니다."
                    : "기간 제외를 해제했습니다. 최근 감상과 영구 제외 설정은 유지됩니다.");
            }
            finally { await RefreshFlagsAsync(media); }
        });
    }

    private async Task SetFlag(bool favorite)
    {
        if (Current is not { } media) return;
        try
        {
            bool desired = (favorite ? Favorite : Excluded).IsChecked == true;
            await Task.Run(() => { if (favorite) database.SetFavorite(media.Item.Id, desired); else database.SetRandomExcluded(media.Item.Id, desired); });
        }
        finally { await RefreshFlagsAsync(media); }
    }
    private async void FavoriteChanged(object s, RoutedEventArgs e) => await Run(() => SetFlag(true));
    private async void ExcludedChanged(object s, RoutedEventArgs e) => await Run(() => SetFlag(false));
    private async void SaveSettings(object s, RoutedEventArgs e) => await Run(async () =>
    {
        try
        {
            if (!int.TryParse(Days.Text, out int days)) throw new ArgumentException("제외 기간은 0~36500일 정수로 입력하세요.");
            var settings = new AppSettings(days, ResumeModeBox.SelectedIndex == 0 ? ResumeMode.Resume : ResumeMode.FromStart);
            settings.Validate(); await Task.Run(() => database.SaveSettings(settings));
            ShowStatus("설정을 저장했습니다. 다음 열기부터 적용합니다.");
        }
        finally
        {
            var settings = await Task.Run(database.GetSettings);
            exclusionDays = settings.HistoryExclusionDays;
            Days.Text = exclusionDays.ToString();
            ResumeModeBox.SelectedIndex = settings.ResumeMode == ResumeMode.Resume ? 0 : 1;
        }
    });
    public async Task CheckpointAsync()
    {
        if (Current is not { Token: { } token } media || Coordinator.View.Phase != SessionPhase.Active) return;
        var progress = media.Capture(token);
        if (!Coordinator.ObserveProgress(token, progress) || (savedToken == token && saved == progress)) return;
        await Task.Run(() => database.SaveProgress(token.ItemId, progress, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        saved = progress; savedToken = token;
    }
    private void UpdateCancelButton()
    {
        CancelButton.Visibility = !closing && !exitRequested && Coordinator.PreparingToken is not null
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task Tick()
    {
        if (busy) UpdateCancelButton();
        if (!busy && excludedUntil <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            excludedUntil = null;
            UpdatePeriodControl();
        }
        if (applicationClosing || busy || closing || exitRequested || Coordinator.View.Phase != SessionPhase.Active) return;
        try
        {
            if (Current?.Video is { } video)
            {
                var snapshot = video.Snapshot(Current.VideoVisit);
                // Stop drops tracks. On replay the list can return before a track is enabled.
                if (!video.RestoredCompleted && snapshot.State is VLCState.Playing or VLCState.Paused or VLCState.Stopped or VLCState.Ended)
                {
                    var (id, count, _) = video.SubtitleSelection(Current.VideoVisit);
                    int listed = SubtitleTracks.SelectedItem is TrackDescription track ? track.Id : -1;
                    if (listed != id || SubtitleTracks.Items.Count != count)
                    {
                        string? label = RefreshTrackSelections(video, Current.VideoVisit);
                        if (snapshot.State is VLCState.Stopped or VLCState.Ended) ShowStatus("영상을 재생한 뒤 자막을 선택하세요.");
                        else if (id < 0) ShowStatus("자막이 꺼져 있습니다.");
                        else if (label is not null) ShowStatus("자막: " + label);
                    }
                }
                if (!seeking)
                {
                    // A playback tick must not turn a programmatic slider update into another seek.
                    updatingPosition = true;
                    try
                    {
                        Position.Maximum = Math.Max(1, snapshot.DurationMs);
                        Position.Value = snapshot.Progress.VideoPositionMs!.Value;
                        Position.IsEnabled = snapshot.Seekable;
                    }
                    finally { updatingPosition = false; }
                }
                if (snapshot.Error is { } error && Status.Text != error) ShowStatus(error, string.Join("\n", video.Diagnostics.TakeLast(24)));
                string state = snapshot.State switch
                {
                    VLCState.Playing => "재생 중",
                    VLCState.Paused => "일시정지",
                    VLCState.Stopped => "정지",
                    VLCState.Ended => "재생 완료",
                    VLCState.Buffering => "버퍼링 중",
                    VLCState.Error => "재생 오류",
                    _ => "준비 중"
                };
                TimeText.Text = $"{TimeSpan.FromMilliseconds(snapshot.Progress.VideoPositionMs!.Value):hh\\:mm\\:ss} / {TimeSpan.FromMilliseconds(snapshot.DurationMs):hh\\:mm\\:ss}  {state}";
            }
            if (DateTime.UtcNow - lastCheckpoint >= TimeSpan.FromSeconds(5))
            { lastCheckpoint = DateTime.UtcNow; await Run(CheckpointAsync, whileHidden: true); }
        }
        catch (Exception ex) { ShowStatus(ex.Message); }
    }
    private async Task VideoCommand(Func<PreparedVideo, VideoVisit, Task> action, bool checkpoint = false)
    {
        await Run(async () =>
        {
            if (Current?.Video is not { } video || Coordinator.View.Phase != SessionPhase.Active) return;
            await action(video, Current.VideoVisit);
            if (checkpoint) await CheckpointAsync();
        });
    }
    private Task VideoAction(Action<PreparedVideo, VideoVisit> action, bool checkpoint = false) =>
        VideoCommand((v,t) => { action(v,t); return Task.CompletedTask; }, checkpoint);
    private async void Play(object s, RoutedEventArgs e) => await VideoCommand(async (v,t) => { await v.PlayAsync(t); v.SetVolume(t,(int)Volume.Value); v.SetMuted(t,Muted.IsChecked == true); });
    private async void Pause(object s, RoutedEventArgs e) => await VideoAction((v,t) => v.SetPaused(t,true), true);
    private async void Stop(object s, RoutedEventArgs e) => await VideoCommand((v,t) => v.StopAsync(t), true);
    private async void SeekBack(object s, RoutedEventArgs e) => await VideoCommand(async (v,t) => { await v.SeekAsync(t,v.CaptureProgress(t).VideoPositionMs!.Value-10000); });
    private async void SeekForward(object s, RoutedEventArgs e) => await VideoCommand(async (v,t) => { await v.SeekAsync(t,v.CaptureProgress(t).VideoPositionMs!.Value+10000); });
    private async void VolumeChanged(object s, RoutedPropertyChangedEventArgs<double> e) { if (Coordinator is not null) await VideoAction((v,t) => v.SetVolume(t,(int)e.NewValue)); }
    private async void Mute(object s, RoutedEventArgs e) => await VideoAction((v,t) => v.SetMuted(t,Muted.IsChecked == true));
    private async void RateChanged(object s, SelectionChangedEventArgs e) { if (Coordinator is not null) await VideoAction((v,t) => v.SetRate(t,new float[]{.5f,1,1.5f,2}[Rate.SelectedIndex])); }
    private void RefreshTracks(object s, RoutedEventArgs e)
    {
        if (Current?.Video is not { } video) return;
        RefreshTrackSelections(video, Current.VideoVisit, includeAudio: true);
    }

    private string? RefreshTrackSelections(PreparedVideo video, VideoVisit visit, bool includeAudio = false)
    {
        var (id, _, path) = video.SubtitleSelection(visit);
        refreshing = true;
        try
        {
            if (includeAudio) AudioTracks.ItemsSource = video.AudioTracks(visit);
            SubtitleTracks.ItemsSource = video.SubtitleTracks(visit);
            SubtitleTracks.SelectedItem = SubtitleTracks.Items.Cast<object>()
                .FirstOrDefault(item => item is TrackDescription track && track.Id == id);
            ExternalSubtitles.SelectedItem = ExternalSubtitles.Items.Cast<ExternalSubtitleCandidate>()
                .FirstOrDefault(file => string.Equals(file.Path, path, StringComparison.OrdinalIgnoreCase));
            return Path.GetFileName(path) ?? (SubtitleTracks.SelectedItem is TrackDescription track ? track.Name : null);
        }
        finally { refreshing = false; }
    }

    private Task SelectSubtitle(int id) => VideoCommand(async (video, visit) =>
    {
        bool selected = id < 0 ? video.DisableSubtitles(visit) : await video.SetSubtitleTrackAsync(visit, id);
        if (applicationClosing || closing || exitRequested || Current?.Video != video) return;
        string? label = RefreshTrackSelections(video, visit);
        if (!selected) ShowStatus("자막 트랙을 변경하지 못했습니다.");
        else if (id < 0) ShowStatus("자막을 껐습니다.");
        else ShowStatus("자막: " + (label ?? id.ToString()));
    });
    private async void AudioTrackChanged(object s, SelectionChangedEventArgs e) { if (!refreshing && AudioTracks.SelectedItem is TrackDescription track) await VideoAction((v,t) => v.SetAudioTrack(t,track.Id)); }
    private async void SubtitleTrackChanged(object s, SelectionChangedEventArgs e)
    {
        if (!refreshing && SubtitleTracks.SelectedItem is TrackDescription track) await SelectSubtitle(track.Id);
    }
    private async Task Subtitle(string path)
    {
        if (Current?.Video is not { } video) return;
        var current = Current;
        if (applicationClosing || closing || exitRequested) return;
        bool StillCurrent() => !applicationClosing && !closing && !exitRequested && Current == current;
        try
        {
            if (!video.RestoredCompleted && video.Snapshot(current.VideoVisit).State is VLCState.Stopped or VLCState.Ended)
            {
                ShowStatus("영상을 재생한 뒤 자막을 선택하세요.");
                return;
            }
            var ticket = viewingAccess is null ? null : await viewingAccess.CheckAsync(current.Item.Path, CancellationToken.None);
            if (!StillCurrent()) return;
            var result = await video.LoadExternalSubtitleAsync(current.VideoVisit, path);
            if (!StillCurrent() || (ticket is not null && !viewingAccess!.IsCurrent(ticket))) return;
            if (result.Success) ShowStatus("자막: " + Path.GetFileName(path));
            else ShowStatus("자막을 열지 못했습니다. 영상 재생은 유지합니다.", result.Error);
        }
        finally
        {
            // A rejected access check must not leave the attempted file selected and block retry.
            if (StillCurrent()) RefreshTrackSelections(video, current.VideoVisit);
        }
    }
    private async void ExternalChanged(object s, SelectionChangedEventArgs e) { if (!refreshing && ExternalSubtitles.SelectedItem is ExternalSubtitleCandidate c) await Run(() => Subtitle(c.Path)); }
    private async void LoadSubtitle(object s, RoutedEventArgs e) => await Run(async () =>
    {
        var dialog = new OpenFileDialog { Filter="자막|*.srt;*.smi" };
        bool? selected;
        modalInputDepth++;
        try { selected = dialog.ShowDialog(this); }
        finally { modalInputDepth--; }
        if (selected == true && !closing && !exitRequested) await Subtitle(dialog.FileName);
    });
    private async void DisableSubtitles(object s, RoutedEventArgs e) => await SelectSubtitle(-1);
    private void BeginSeek(object sender, DragStartedEventArgs e) => seeking = true;
    private async void EndSeek(object sender, DragCompletedEventArgs e)
    {
        seeking = false;
        if (!e.Canceled && CanAcceptVideoInput) await SeekToPositionAsync(Position.Value);
    }
    private async void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // Slider keyboard commands and track clicks commit immediately. Thumb drags commit on release.
        if (!updatingPosition && !seeking && Coordinator is not null && CanAcceptVideoInput)
            await SeekToPositionAsync(e.NewValue);
    }
    private Task SeekToPositionAsync(double milliseconds) =>
        VideoCommand((video, visit) => video.SeekAsync(visit, (long)milliseconds));

    private void Fullscreen(object s, RoutedEventArgs e)
    {
        if (!CanAcceptSessionInput) return;
        SetFullscreen(!fullscreen);
    }

    private void OnPreviewMouseActivity(object sender, MouseEventArgs e)
    {
        if (!fullscreen) return;
        // Changing the hit target during layout can send MouseMove at the same position.
        Point position = e.GetPosition(this);
        if (position == lastFullscreenPointer) return;
        lastFullscreenPointer = position;
        ShowFullscreenControls();
    }
    private void OnPreviewMouseActivity(object sender, MouseButtonEventArgs e) => ShowFullscreenControls();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (fullscreen) ShowFullscreenControls();
        if (e.Handled || !IsEnabled || closing || exitRequested || PreparedVideo.PrivacyMuted || imeComposing
            || modalInputDepth > 0
            || e.Key is Key.ImeProcessed or Key.DeadCharProcessed
            || IsShortcutInputControl(e.OriginalSource as DependencyObject)
            || IsShortcutInputControl(Keyboard.FocusedElement as DependencyObject)) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TryHandleShortcut(key, Keyboard.Modifiers, e.IsRepeat)) e.Handled = true;
    }

    private void CompositionStarted(object sender, TextCompositionEventArgs e) => imeComposing = true;
    private void CompositionCompleted(object sender, TextCompositionEventArgs e) => imeComposing = false;

    private bool CanAcceptViewingInput => IsEnabled && !busy && !closing && !exitRequested && !PreparedVideo.PrivacyMuted;
    private bool CanAcceptSessionInput => CanAcceptViewingInput && SessionControls.IsEnabled;
    private bool CanAcceptVideoInput => CanAcceptViewingInput && VideoControls.IsEnabled;

    private bool TryHandleShortcut(Key key, ModifierKeys modifiers, bool isRepeat)
    {
        if (modifiers == ModifierKeys.None)
        {
            switch (key)
            {
                case Key.F:
                    if (Current is null) return true;
                    if (CanAcceptSessionInput && Favorite.IsEnabled && !isRepeat)
                    {
                        Favorite.IsChecked = Favorite.IsChecked != true;
                        FavoriteChanged(Favorite, new RoutedEventArgs());
                    }
                    return true;
                case Key.B:
                    if (CanAcceptSessionInput && !isRepeat) Previous(this, new RoutedEventArgs());
                    return true;
                case Key.N:
                    if (CanAcceptSessionInput && !isRepeat) Next(this, new RoutedEventArgs());
                    return true;
                case Key.I:
                    if (Current is null) return true;
                    if (CanAcceptSessionInput && Suppressed.IsEnabled && !isRepeat)
                    {
                        Suppressed.IsChecked = Suppressed.IsChecked != true;
                        SuppressedChanged(Suppressed, new RoutedEventArgs());
                    }
                    return true;
                case Key.Delete:
                    if (DeleteButton.IsEnabled && CanAcceptViewingInput && !isRepeat)
                        DeleteCurrent(DeleteButton, new RoutedEventArgs());
                    return true;
                case Key.F11:
                    if (CanAcceptSessionInput && !isRepeat) SetFullscreen(!fullscreen);
                    return true;
                case Key.Escape:
                    if (!fullscreen) return false;
                    if (CanAcceptSessionInput && !isRepeat) SetFullscreen(false);
                    return true;
                case Key.PageUp:
                case Key.PageDown:
                    if (Current?.ComicContent is null) return false;
                    if (CanAcceptViewingInput && Current.ComicContent.IsEnabled)
                    {
                        var media = Current;
                        int delta = key == Key.PageUp ? -1 : 1;
                        _ = Run(() => media.MoveComicPageFromShortcutAsync(delta));
                    }
                    return true;
                case Key.Space:
                    if (Current?.Video is not { } spaceVideo) return false;
                    if (CanAcceptVideoInput && !isRepeat)
                    {
                        if (spaceVideo.Snapshot(Current.VideoVisit).State == VLCState.Playing)
                            Pause(this, new RoutedEventArgs());
                        else
                            Play(this, new RoutedEventArgs());
                    }
                    return true;
                case Key.Left:
                case Key.Right:
                    if (Current?.Video is null) return false;
                    if (CanAcceptVideoInput)
                    {
                        long delta = key == Key.Left ? -5000 : 5000;
                        _ = VideoCommand(async (video, visit) =>
                            { await video.SeekAsync(visit, video.CaptureProgress(visit).VideoPositionMs!.Value + delta); });
                    }
                    return true;
                case Key.Up:
                case Key.Down:
                    if (Current?.Video is null) return false;
                    if (CanAcceptVideoInput)
                        Volume.Value = Math.Clamp(Volume.Value + (key == Key.Up ? 5 : -5), Volume.Minimum, Volume.Maximum);
                    return true;
                case Key.M:
                    if (Current?.Video is null) return false;
                    if (CanAcceptVideoInput && !isRepeat)
                    {
                        Muted.IsChecked = Muted.IsChecked != true;
                        Mute(Muted, new RoutedEventArgs());
                    }
                    return true;
            }
        }

        if (TryGetComicZoomDirection(key, modifiers, out int zoomDirection))
        {
            if (Current?.ComicContent is null) return false;
            if (CanAcceptViewingInput && Current.ComicContent.IsEnabled)
            {
                var media = Current;
                _ = Run(() =>
                {
                    media.AdjustComicZoomFromShortcut(zoomDirection);
                    return Task.CompletedTask;
                });
            }
            return true;
        }

        if (modifiers == ModifierKeys.Control && (key is Key.D0 or Key.NumPad0))
        {
            if (Current?.ComicContent is null) return false;
            if (CanAcceptViewingInput && Current.ComicContent.IsEnabled)
            {
                var media = Current;
                _ = Run(() =>
                {
                    media.FitComicToWindowFromShortcut();
                    return Task.CompletedTask;
                });
            }
            return true;
        }

        return false;
    }

    private static bool TryGetComicZoomDirection(Key key, ModifierKeys modifiers, out int direction)
    {
        direction = 0;
        if (modifiers == ModifierKeys.Control && key is (Key.Add or Key.Subtract or Key.OemMinus))
            direction = key == Key.Add ? 1 : -1;
        else if ((modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            && key == Key.OemPlus)
            direction = 1;
        return direction != 0;
    }

    private static bool IsShortcutInputControl(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is TextBoxBase or PasswordBox or ItemsControl or RangeBase) return true;
            element = element switch
            {
                ContentElement content => ContentOperations.GetParent(content),
                Visual visual => VisualTreeHelper.GetParent(visual),
                _ => LogicalTreeHelper.GetParent(element)
            };
        }
        return false;
    }

    private void SetFullscreen(bool enabled)
    {
        if (closing || exitRequested || PreparedVideo.PrivacyMuted || fullscreen == enabled) return;
        if (enabled)
        {
            previousState = WindowState;
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
            lastFullscreenPointer = Mouse.GetPosition(this);
            fullscreen = true;
            fullscreenControlsVisible = true;
            ApplyFullscreenControlsVisibility();
            ShowFullscreenControls();
            Keyboard.Focus(this);
        }
        else
        {
            fullscreenControlsTimer.Stop();
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = previousState;
            fullscreen = false;
            fullscreenControlsVisible = true;
            ApplyFullscreenControlsVisibility();
        }
    }

    private void ShowFullscreenControls()
    {
        if (!fullscreen || PreparedVideo.PrivacyMuted) return;
        fullscreenControlsVisible = true;
        ApplyFullscreenControlsVisibility();
        fullscreenControlsTimer.Stop();
        fullscreenControlsTimer.Start();
    }

    private void HideFullscreenControls()
    {
        if (!fullscreen || !fullscreenControlsVisible) return;
        if (!IsEnabled || PreparedVideo.PrivacyMuted || Coordinator.PreparingToken is not null || Coordinator.View.Phase == SessionPhase.SaveFailed
            || IsShortcutInputControl(Keyboard.FocusedElement as DependencyObject))
        {
            fullscreenControlsTimer.Stop();
            fullscreenControlsTimer.Start();
            return;
        }
        Keyboard.Focus(this);
        lastFullscreenPointer = Mouse.GetPosition(this);
        fullscreenControlsVisible = false;
        ApplyFullscreenControlsVisibility();
    }

    private void ApplyFullscreenControlsVisibility()
    {
        bool visible = !fullscreen || fullscreenControlsVisible;
        TopChrome.Visibility = BottomChrome.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        VideoControls.Visibility = Current?.Video is null || !visible ? Visibility.Collapsed : Visibility.Visible;
        Current?.SetFullscreenControlsVisible(visible);
    }
    public void BeginApplicationClosing()
    {
        applicationClosing = true;
        SetExitRequested(true);
    }
    public void SetExitRequested(bool value)
    {
        exitRequested = value;
        Current?.Video?.SetExitRequested(value || applicationClosing || closing);
        libraryBrowser?.SetExitRequested(value);
        if (value && libraryDialog is { IsVisible: true })
            libraryDialog.Close();
        Coordinator.SetExitRequested(value);
        Controls();
    }
    public Task<bool> RequestCloseAsync()
    {
        Dispatcher.VerifyAccess();
        if (allowClose) return Task.FromResult(true);
        if (closeTask is { IsCompleted: false }) return closeTask;
        closing = true; CloseError = null;
        Current?.Video?.SetExitRequested(true);
        Coordinator.SetExitRequested(true);
        Controls();
        Cancel(this, new RoutedEventArgs());
        return closeTask = CloseCoreAsync();
    }
    private async Task<bool> CloseCoreAsync()
    {
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        try
        {
            await command;
            await Coordinator.WhenIdleAsync();
            if (Current is { } media) await media.WhenIdleAsync();
            if (deletions?.GloballyBlocked == true || deletions?.HasIncompleteSuccess == true)
                throw new InvalidOperationException("삭제 복구 확인/재시도로 DB·저널 정리를 완료하세요.");
            if (Coordinator.View.Phase == SessionPhase.SaveFailed)
                throw new InvalidOperationException("저장 재시도 또는 감상 복귀로 현재 방문을 해결하세요.");
            var result = await Coordinator.LeaveAsync(Guid.NewGuid());
            if (result.Status is not (SessionStatus.Completed or SessionStatus.NoOp) || result.Error is not null
                || Coordinator.ReleaseError is not null)
                throw new InvalidOperationException(result.Error ?? Coordinator.ReleaseError ?? "현재 방문의 저장·삭제 복구를 확인하세요.");
            allowClose = true;
            Close();
            return true;
        }
        catch (Exception ex)
        {
            closeAfterRetry = Coordinator.View.Phase == SessionPhase.SaveFailed;
            CloseError = ex.Message;
            ShowStatus("종료하지 않았습니다. " + ex.Message);
            ShowFullscreenControls();
            return false;
        }
        finally
        {
            closing = false;
            Current?.Video?.SetExitRequested(exitRequested || applicationClosing);
            Coordinator.SetExitRequested(exitRequested);
            Controls();
        }
    }
    private async void OnClosing(object? s, CancelEventArgs e)
    {
        if (allowClose) return;
        e.Cancel = true;
        await RequestCloseAsync();
    }
}
