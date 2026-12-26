using System.IO;
using System.Windows;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Data;

namespace RandomMultimediaManager.App;

public partial class App : Application
{
    internal bool PlayerEntry { get; init; }
    private Lifecycle.TrayIcon? tray;
    private Lifecycle.GlobalHotKeys? keys;
    private int requestedExitCode;
    private FolderLaunch? folderLaunch;
    private MainWindow? folderTarget;
    private string? folderError;
    public Lifecycle.AppLifecycle? Lifecycle { get; private set; }
    public Deletion.DeletionService Deletions { get; private set; } = null!;
    public LibraryDatabase Database { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        LaunchRequest request;
        try
        {
            request = LaunchRequest.Parse(e.Args, PlayerEntry);
            string channel = FolderLaunch.Channel;
            try { folderLaunch = new FolderLaunch(channel); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var reply = await FolderLaunch.SendAsync(channel, request);
                if (reply is FolderReply.Busy or FolderReply.Invalid)
                    MessageBox.Show("앱 시작이나 진행 중인 작업이 끝난 뒤 다시 시도하세요.", "Random Multimedia Manager");
                await RequestShutdownAsync(reply == FolderReply.Accepted ? 0 : 1);
                return;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
            or TimeoutException or OperationCanceledException)
        {
            MessageBox.Show("요청을 열 수 없습니다. 파일 종류와 경로, 실행 중인 앱을 확인해 주세요.", "Random Multimedia Manager",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            await RequestShutdownAsync(1);
            return;
        }
        // Reply Busy even while startup recovery has a dialog open. Do not queue a
        // timed-out request that could unexpectedly start playback after recovery.
        _ = ListenForFoldersAsync(folderLaunch);
        try
        {
            Database = await Task.Run(() => LibraryDatabase.Open());
            Deletions = new(Database, new Deletion.DeletionJournal(System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(LibraryDatabase.DefaultPath)!, "delete-journal")), Deletion.WindowsFileDeletion.DeleteAsync);
            await Deletions.InitializeAsync();
            await Deletion.DeletionDialogs.RecoverAsync(Deletions);
            if (Deletions.GloballyBlocked) { await RequestShutdownAsync(1); return; }
            var main = new MainWindow(Database, Deletions);
            MainWindow = main;
            Lifecycle = new(main, Database, Deletions, () => tray?.EnsureAvailable() == true,
                () => keys?.HideRegistered == true, () => tray?.Dispose(), () => base.Shutdown(requestedExitCode));
            main.Lifecycle = Lifecycle;
            // A direct request can use the registered index without a manager flash or
            // discovery on unrelated sources. Start background scans on first management use.
            main.Loaded += (_, _) => main.Scans.Start();
            main.ConfigureUpdates(new Updates.GitHubUpdates(),
                new Updates.UpdatePreferences(Path.GetDirectoryName(LibraryDatabase.DefaultPath)!));
            var unavailable = new List<string>();
            // Independent attempts: tray construction failure must not skip key registration.
            try
            {
                keys = new(Lifecycle.ToggleHidden, () => _ = Lifecycle.ExitAsync());
                if (!keys.HideRegistered) unavailable.Add("Ctrl+Shift+H 모두 숨기기/복원 등록 실패");
                if (!keys.ExitRegistered) unavailable.Add("Ctrl+Shift+Q 빠른 종료 등록 실패");
            }
            catch (Exception ex) { unavailable.Add("전역 키 등록 실패: " + ex.Message); }
            try
            {
                tray = new(Lifecycle.Restore, () => _ = Lifecycle.ExitAsync(), Lifecycle.TrayUnavailable,
                    Lifecycle.ToggleHidden, Lifecycle.Privacy, Lifecycle.QuickHideUnavailableReason);
            }
            catch (Exception ex) { unavailable.Add("트레이 생성 실패: " + ex.Message); }
            if (Lifecycle.QuickHideUnavailableReason() is { } reason) unavailable.Add(reason);
            if (folderError is not null) unavailable.Add(folderError);
            if (unavailable.Count == 0) main.ShowLifecycleError("Ctrl+Shift+H 모두 숨기기/복원 · Ctrl+Shift+Q 빠른 종료");
            else main.ShowLaunchWarning(string.Join(" · ", unavailable));
            folderTarget = main;
            if (main.HandleLaunch(request) != FolderReply.Accepted)
            {
                main.ShowManager();
                main.ShowLifecycleError("요청을 처리할 수 없습니다. 진행 중인 작업을 마친 후 다시 시도하세요.");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"데이터를 열 수 없습니다.\n{ex.Message}", "Random Multimedia Manager",
                MessageBoxButton.OK, MessageBoxImage.Error);
            await RequestShutdownAsync(1);
        }
    }

    private async Task ListenForFoldersAsync(FolderLaunch listener)
    {
        try
        {
            await listener.ListenAsync(request => folderTarget?.HandleLaunch(request) ?? FolderReply.Busy);
        }
        catch (Exception ex)
        {
            folderError = "탐색기 요청을 받을 수 없습니다. " + ex.Message;
            if (Lifecycle?.State != LifecycleState.Exited) folderTarget?.ShowLaunchWarning(folderError);
        }
    }

    // All app-controlled termination requests use this boundary. Only the lifecycle's
    // terminal callback calls WPF Shutdown after actual IO and resource drain.
    public Task<bool> RequestShutdownAsync(int exitCode = 0)
    {
        Dispatcher.VerifyAccess();
        if (exitCode != 0) requestedExitCode = exitCode;
        if (Lifecycle is not null) return Lifecycle.ExitAsync();
        // Startup recovery has not constructed/started the scan coordinator yet.
        base.Shutdown(requestedExitCode);
        return Task.FromResult(true);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (Lifecycle is null) return; // No scan IO before lifecycle creation.
        // WPF cannot await this OS notification. Defer synchronously, then reuse the
        // dispatcher-owned asynchronous exit, preserving ExitBlocked/retry/restore.
        e.Cancel = true;
        _ = RequestShutdownAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Normal exit already completed DB/tray/hook cleanup in AppLifecycle.
        // Keep the restoration key until all potentially failing cleanup is past.
        folderLaunch?.Dispose();
        Database?.Dispose();
        tray?.Dispose();
        Lifecycle?.DisposePrivacy();
        keys?.Dispose();
        base.OnExit(e);
    }
}
