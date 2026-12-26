using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RandomMultimediaManager.App;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Deletion;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Updates;

internal static class UpdateWindowVerification
{
    private static readonly UpdateOffer Offer = new("v91.0.1", "변경 사항\n두 번째 줄",
        new Uri("https://github.com/" + ProductRelease.Repository + "/releases/tag/v91.0.1"),
        1048576, new string('a', 64));

    public static async Task Run()
    {
        string root = Directory.CreateTempSubdirectory("rmm-update-ui-").FullName;
        try
        {
            var preferences = new UpdatePreferences(root);
            Check(!preferences.Enabled, "opt-in defaults to off");
            string preferenceFile = Path.Combine(root, "updates-on-start.txt");
            File.WriteAllText(preferenceFile, "true?");
            Check(!preferences.Enabled, "malformed setting does not opt in");
            await WithManager(root, async (main, service, life) =>
            {
                Check(service.Checks == 0 && !main.CheckOnStartup.IsChecked && !main.UpdatePanel.IsVisible,
                    "manager does not contact GitHub without opt-in");
                using (File.Open(preferenceFile, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    main.CheckOnStartup.IsChecked = true;
                    Click(main.CheckOnStartup);
                    Check(!main.CheckOnStartup.IsChecked && main.UpdateStatus.Text.Contains("저장하지 못했습니다"),
                        "write failure keeps saved opt-in state");
                    Click(main.DismissUpdate);
                }
                main.CheckOnStartup.IsChecked = true;
                Click(main.CheckOnStartup);
                Check(new UpdatePreferences(root).Enabled && service.Checks == 0, "startup preference persisted");
                await ManualChecks(main, service, life);
            });
            await WithManager(root, async (main, service, life) =>
            {
                service.Check.SetException(new InvalidOperationException("offline"));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(!main.UpdatePanel.IsVisible, "automatic failures stay quiet");
                life.HideMain();
                life.Restore();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(service.Checks == 1, "restoring the manager does not repeat the startup check");
            });
            await WithManager(root, async (main, service, life) =>
            {
                service.Check.SetResult(Offer);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(main.UpdateAction.IsVisible && service.Downloads == 0, "automatic offer waits for consent");
                main.ReleaseChanges.IsChecked = true;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(main.ReleaseNotes.IsVisible && main.UpdatePanel.ActualHeight < 160,
                    "expanded notes fit the minimum window");
                Click(main.Manage);
                Click(main.CheckUpdates);
                Check(main.ManagementPane.IsVisible && !main.UpdatePanel.IsVisible && service.Checks == 1,
                    "category editor blocks update actions");
            });
            await WithManager(root, async (main, service, life) =>
            {
                Check(main.CheckOnStartup.IsChecked && service.Checks == 1 && !main.UpdatePanel.IsVisible,
                    "optional check starts quietly with first manager window");
                Click(main.CheckUpdates);
                Check(service.Checks == 1 && main.UpdatePanel.IsVisible, "manual check shares pending startup request");
                service.Check.SetResult(null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(main.UpdateStatus.Text.Contains("최신"), "manual check sees pending result");
                main.CheckOnStartup.IsChecked = false;
                Click(main.CheckOnStartup);
                Check(!preferences.Enabled, "startup check can be disabled");
                Click(main.CheckUpdates);
                var request = service.Token;
                Check(await life.ExitAsync() && request.IsCancellationRequested, "normal exit cancels pending check");
                service.Check.SetResult(Offer);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(main.UpdatePanel.Visibility == Visibility.Collapsed && service.Starts == 0,
                    "late exit response cannot present or install an update");
            });
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task ManualChecks(MainWindow main, FakeUpdates service, AppLifecycle life)
    {
        Click(main.CheckUpdates);
        Click(main.CheckUpdates);
        Check(service.Checks == 1 && !main.CheckUpdates.IsEnabled, "single in-flight check");
        service.Check.SetResult(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(main.UpdateStatus.Text.Contains(ProductRelease.Tag) && !main.UpdateAction.IsVisible, "current version");

        Click(main.CheckUpdates);
        service.Check.SetException(new IOException("private detail"));
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(main.UpdateStatus.Text.Contains("못했습니다") && !main.UpdateDetail.Text.Contains("private detail"),
            "check errors do not expose raw exceptions");

        Click(main.CheckUpdates);
        service.Check.SetResult(Offer with { Sha256 = null });
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Click(main.UpdateAction);
        Check(main.UpdateDetail.Text.Contains("소스") && main.ReleaseNotes.Text == Offer.Notes &&
            !main.UpdateAction.IsVisible && service.Downloads == 0, "source-only release shows notes without install");

        Click(main.CheckUpdates);
        life.HideAll();
        Check(service.Token.IsCancellationRequested && !main.UpdatePanel.IsVisible, "privacy hide cancels update");
        life.Restore();
        var stale = service.Check;
        Click(main.CheckUpdates);
        service.Check.SetResult(Offer);
        stale.SetResult(null);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(main.UpdateAction.IsVisible && main.UpdateStatus.Text.Contains(Offer.Tag) && service.Downloads == 0,
            "late response cannot overwrite new offer or start a download");

        Click(main.UpdateAction);
        Click(main.UpdateAction);
        service.Progress.Report(43);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(service.Downloads == 1 && main.DownloadProgress.IsVisible && main.DownloadProgress.Value == 43,
            "single confirmed download shows progress");
        Click(main.DismissUpdate);
        Check(service.Token.IsCancellationRequested, "cancel reaches downloader");
        service.Progress.Report(99);
        service.Download.SetResult("late");
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(service.Discarded.SequenceEqual(["late"]) && !main.UpdatePanel.IsVisible && service.Starts == 0,
            "late download discarded without launching");

        async Task Stage(string path)
        {
            Click(main.CheckUpdates);
            service.Check.SetResult(Offer);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Click(main.UpdateAction);
            service.Download.SetResult(path);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(main.UpdateAction.IsVisible && main.UpdateAction.Content.ToString()!.Contains("실행") &&
                service.Starts == 0, "ready to install only after second confirmation");
        }
        await Stage("deferred");
        life.HideMain();
        Check(service.Discarded.SequenceEqual(["late", "deferred"]), "tray hide discards unlaunched installer");
        life.Restore();
        await Stage("blocked");
        service.FailStart = true;
        Click(main.UpdateAction);
        Check(main.UpdateStatus.Text.Contains("실행하지 못했습니다") && !main.UpdateAction.IsVisible &&
            main.IsVisible && service.Starts == 0, "installer error keeps manager open");
        service.FailStart = false;
        await Stage("ready");
        Click(main.UpdateAction);
        Click(main.UpdateAction);
        Check(service.Starts == 1 && service.StartedPath == "ready" && main.UpdateDetail.Text.Contains("종료") &&
            life.State == LifecycleState.Visible && main.IsVisible, "one installer launch, manager waits for user exit");
    }

    private static async Task WithManager(string root, Func<MainWindow, FakeUpdates, AppLifecycle, Task> test)
    {
        using var db = LibraryDatabase.Open(Path.Combine(root, "test.db"));
        var deletes = new DeletionService(db, new DeletionJournal(Path.Combine(root, "journal")),
            _ => throw new InvalidOperationException("Unexpected deletion"));
        await deletes.InitializeAsync();
        var main = new MainWindow(db, deletes) { Width = 820, Height = 520, ShowActivated = false, ShowInTaskbar = false };
        int exits = 0;
        var life = new AppLifecycle(main, db, deletes, () => true, () => true, () => { }, () => exits++);
        var service = new FakeUpdates();
        main.Lifecycle = life;
        main.ConfigureUpdates(service, new UpdatePreferences(root));
        try
        {
            main.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await test(main, service, life);
            Check(await life.ExitAsync() && exits == 1, "single terminal shutdown");
        }
        finally
        {
            await main.StopScanningAsync();
            life.DisposePrivacy();
            main.Lifecycle = null;
            main.Close();
        }
    }

    private static void Click(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
        Console.WriteLine("PASS update UI " + message);
    }

    // Intentionally ignores cancellation so a late reply can race a new check or shutdown.
    private sealed class FakeUpdates : IUpdateService
    {
        internal int Checks, Downloads, Starts;
        internal bool FailStart;
        internal string? StartedPath;
        internal readonly List<string> Discarded = [];
        internal TaskCompletionSource<UpdateOffer?> Check = null!;
        internal TaskCompletionSource<string> Download = null!;
        internal IProgress<int> Progress = null!;
        internal CancellationToken Token;

        public Task<UpdateOffer?> CheckAsync(CancellationToken cancellationToken)
        {
            Checks++;
            Token = cancellationToken;
            Check = new();
            return Check.Task;
        }

        public Task<string> DownloadAsync(UpdateOffer offer, IProgress<int> percent, CancellationToken cancellationToken)
        {
            Downloads++;
            Token = cancellationToken;
            Progress = percent;
            Download = new();
            return Download.Task;
        }

        public void DiscardInstaller(UpdateOffer offer, string localPath) => Discarded.Add(localPath);
        public void StartInstaller(UpdateOffer offer, string localPath)
        {
            if (FailStart) throw new InvalidOperationException("private detail");
            Starts++;
            StartedPath = localPath;
        }
    }
}
