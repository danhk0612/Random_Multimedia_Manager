using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Data.Sqlite;
using RandomMultimediaManager.App;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Deletion;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.Core;

internal static partial class FolderWorkflowVerification
{
    // Disposable files only. No Explorer, user settings, global keys or real tray.
    private static async Task VerifyPlayerLaunchesAsync()
    {
        await InLibrary(async (main, db, file, life) =>
        {
            main.ShowLaunchWarning("복원 단축키 등록 실패");
            Check(main.HandleLaunch(LaunchRequest.Parse([], playerEntry: true)) == FolderReply.Accepted,
                "player entry starts without management");
            await Until(() => main.Viewing is { SettingsControls.IsEnabled: true, Options.IsChecked: true } &&
                main.Viewing.Days.Text == "7", "standalone settings");
            var player = main.Viewing!;
            Check(!main.HasShownManager && player.IsVisible && player.Owner is null, "standalone player has its own window");
            Check(Equals(player.ReturnButton.Content, "‹ 관리 화면으로") && player.Status.Text.Contains("폴더를 등록"),
                "an empty player directs the user to folder registration");
            Check(player.LaunchWarning.IsVisible && player.LaunchWarning.Text.Contains("복원 단축키"),
                "the standalone player displays missing restoration options");
            Check(main.HandleLaunch(new(LaunchAction.Player)) == FolderReply.Accepted && main.Viewing == player,
                "a second player activation keeps the existing window");
            Check(main.HandleLaunch(new(LaunchAction.Manager)) == FolderReply.Accepted &&
                main.IsVisible && player.IsVisible, "manager entry opens beside an existing player");
            main.Close();
            await Until(() => !main.IsVisible, "main X hides the manager");
            Check(player.IsVisible && life.State == LifecycleState.Hidden, "closing the manager leaves the player alive");
            Click(player.ReturnButton);
            await Until(() => main.Viewing is null && main.IsVisible, "explicit player return");
            Check(main.Manage.IsEnabled && life.State == LifecycleState.Visible, "return button restores management");
        });

        await InLibrary(async (main, db, file, life) =>
        {
            string folder = Path.GetDirectoryName(file)!;
            var category = db.RegisterFolder(null, "책", MediaType.Comic, WindowsPath.Normalize(folder), true);
            await main.Scans.ScanSourceAsync(category.Id);
            var item = db.GetItems(category.CategoryId).Single();
            var selected = new LibraryFileRow(item, "책", null);
            string expected = File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.CurrentCulture);
            Check(item.LastWriteTimeUtc == new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeMilliseconds()
                && selected.LastWriteLabel == expected, $"selected file modified time {selected.LastWriteLabel} expected {expected}");
            Check(main.HandleLaunch(LaunchRequest.Parse(["--random-folder", folder])) == FolderReply.Accepted,
                "a registered directory opens from the shell");
            await Until(() => main.Viewing?.Current?.Item.Id == item.Id && main.Viewing.SessionControls.IsEnabled, "cold random player");
            var player = main.Viewing!;
            Check(!main.HasShownManager && player.FolderScope.IsVisible && player.Owner is null,
                "cold random playback never displays the manager");
            life.HideAll();
            Check(life.IsPrivacyHidden && main.HandleLaunch(new(LaunchAction.Manager)) == FolderReply.Hidden &&
                main.HandleLaunch(LaunchRequest.Parse(["--favorite-file", file])) == FolderReply.Hidden,
                "hidden windows reject both activation and mutation");
            life.Restore();
            Check(!main.HasShownManager && player.IsVisible && !db.GetSessionItem(item.Id).IsFavorite &&
                main.HandleLaunch(LaunchRequest.Parse(["--open-file", file])) == FolderReply.Busy,
                "privacy restore keeps the exact playback and no new command");
            player.Options.IsChecked = true;
            player.Days.Text = "3";
            Click(player.SaveOptions);
            await Until(() => player.SettingsControls.IsEnabled && Equals(player.Period.Content, "3일간 랜덤 제외"), "save custom period");
            player.Period.IsChecked = true;
            player.Period.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Until(() => player.SettingsControls.IsEnabled && db.GetTemporaryExclusion(item.Id, 0).HasValue, "apply timed flag");
            var until = db.GetTemporaryExclusion(item.Id, 0);
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            Check(until > now + 2 * 86_400_000L && until <= now + 3 * 86_400_000L &&
                db.GetHistory(item.Id).Count == 0 && !db.GetSessionItem(item.Id).IsRandomExcluded,
                "period uses saved days, creates no visit and keeps the permanent flag separate");
            player.Days.Text = "0";
            Click(player.SaveOptions);
            await Until(() => player.SettingsControls.IsEnabled && db.GetSettings().HistoryExclusionDays == 0, "zero days");
            Check(player.Period.IsChecked == true && player.Period.IsEnabled && db.GetTemporaryExclusion(item.Id, 0) == until,
                "zero blocks new exclusions while an existing one is reversible");
            player.Period.IsChecked = false;
            player.Period.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await Until(() => player.SettingsControls.IsEnabled && !player.Period.IsEnabled, "disable new period");
            Check(db.GetTemporaryExclusion(item.Id, 0) is null, "zero days permits releasing an old exclusion");
            Check(await player.RequestCloseAsync(), "standalone X saves the visit");
            await Until(() => life.State == LifecycleState.Exited, "standalone exit");
            Check(!main.HasShownManager && db.IsDisposed, "standalone close drains the shared database");
        });

        await InLibrary(async (main, db, file, life) =>
        {
            var source = db.RegisterFolder(null, "읽기", MediaType.Comic, WindowsPath.Normalize(Path.GetDirectoryName(file)!), true);
            await main.Scans.ScanSourceAsync(source.Id);
            var item = db.GetItems(source.CategoryId).Single();
            db.SetTemporaryExclusion(item.Id, true, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            db.SetRandomExcluded(item.Id, true);
            Check(main.HandleLaunch(LaunchRequest.Parse(["--open-file", file])) == FolderReply.Accepted, "manual entry accepted");
            await Until(() => main.Viewing?.Current?.Item.Id == item.Id && main.Viewing.SessionControls.IsEnabled, "direct manual player");
            var player = main.Viewing!;
            Check(!main.HasShownManager && player.Excluded.IsChecked == true && player.Period.IsChecked == true &&
                player.Coordinator.View.Pending?.Origin == VisitOrigin.Manual,
                "manual playback opens the exact excluded file and shows both exclusions");
            var oldMedia = player.Current;
            var pending = player.Coordinator.View.Pending;
            var period = db.GetTemporaryExclusion(item.Id, 0);
            _ = player.Dispatcher.BeginInvoke(new Action(() => Click(player.DeleteButton)));
            await Until(() => player.OwnedWindows.OfType<DeleteConfirmationWindow>().Any(), "deletion confirmation");
            var confirmation = player.OwnedWindows.OfType<DeleteConfirmationWindow>().Single();
            var buttons = ((StackPanel)confirmation.Content).Children.OfType<StackPanel>().Single();
            Click(buttons.Children.OfType<Button>().Single(b => !b.IsCancel));
            await Until(() => player.SessionControls.IsEnabled && player.Current is not null &&
                player.Current != oldMedia, "resume after simulated cancellation");
            Check(player.Period.IsChecked == true && player.Excluded.IsChecked == true &&
                player.Coordinator.View.Pending == pending && db.GetTemporaryExclusion(item.Id, 0) == period,
                "cancelled simulated deletion restores flags, expiry and the pending visit");
            FailVisitCommit(file, true);
            Check(!await life.ExitAsync() && life.State == LifecycleState.ExitBlocked &&
                life.IsPrivacyHidden && !db.IsDisposed, "standalone failed save keeps recovery available");
            FailVisitCommit(file, false);
            life.Restore();
            Check(!main.HasShownManager && player.RetryButton.IsEnabled, "standalone retry visible after explicit restore");
            Click(player.RetryButton);
            await Until(() => life.State == LifecycleState.Exited, "standalone retry must not leave an invisible process");
            Check(!main.HasShownManager && db.IsDisposed, "standalone recovery finishes shutdown");
        }, simulateCancel: true);

        await InLibrary(async (main, db, file, life) =>
        {
            var source = db.RegisterFolder(null, "새 책", MediaType.Comic, WindowsPath.Normalize(Path.GetDirectoryName(file)!), true);
            Check(main.HandleLaunch(LaunchRequest.Parse(["--open-file", file])) == FolderReply.Accepted,
                "a registered but unindexed file offers a scan");
            await Until(() => main.FileChoice.IsVisible && main.FileChoice.IsEnabled, "missing index prompt");
            Check(main.FileCategories.Items.Count == 1 && main.ConfirmChoice.IsEnabled &&
                main.ChoiceMessage.Text.Contains("스캔") && main.Viewing is null, "an explicit scan is required");
            Click(main.ConfirmChoice);
            await Until(() => main.Viewing?.Current?.Item.Path == file && main.Viewing.SessionControls.IsEnabled, "scan-to-file");
            Check(main.Viewing!.Current!.Item.CategoryId == source.CategoryId && db.GetCategories().Count == 1,
                "the scan reuses the registered source and opens only the requested file");
        });

        foreach (bool resume in new[] { false, true })
        {
            await InLibrary(async (main, db, file, life) =>
            {
                var source = db.RegisterFolder(null, "읽기", MediaType.Comic, WindowsPath.Normalize(Path.GetDirectoryName(file)!), true);
                await main.Scans.ScanSourceAsync(source.Id);
                var item = db.GetItems(source.CategoryId).Single();
                Check(main.HandleLaunch(LaunchRequest.Parse(["--open-file", file])) == FolderReply.Accepted,
                    "open a direct player for return recovery");
                await Until(() => main.Viewing?.Current?.Item.Id == item.Id && main.Viewing.SessionControls.IsEnabled, "ready to return");
                var player = main.Viewing!;
                FailVisitCommit(file, true);
                Click(player.ReturnButton);
                await Until(() => player.RetryButton.IsVisible && player.RetryButton.IsEnabled, "retry after failed return");
                FailVisitCommit(file, false);
                Check(!main.HasShownManager && player.IsVisible && db.GetHistory(item.Id).Count == 0,
                    "failed return retains the visit without exposing the manager");
                if (resume)
                {
                    Click(player.ResumeButton);
                    await Until(() => player.SessionControls.IsEnabled && player.Current is not null, "resume instead of returning");
                    Check(!player.ReturnRequested && await player.RequestCloseAsync(), "resuming cancels the return request");
                    await Until(() => life.State == LifecycleState.Exited || main.IsVisible, "after closing resumed visit");
                    Check(!main.HasShownManager && db.IsDisposed, "closing a resumed standalone session exits normally");
                }
                else
                {
                    Click(player.RetryButton);
                    await Until(() => life.State == LifecycleState.Exited || main.IsVisible, "after retrying return");
                    Check(main.IsVisible && main.Viewing is null && !db.IsDisposed && db.GetHistory(item.Id).Count == 1,
                        "successful retry returns to the manager and saves the visit once");
                }
            });
        }

        await InLibrary(VerifyExplorerFilesAsync);
    }

    private static void FailVisitCommit(string file, bool fail)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Path.GetDirectoryName(file)!, "test.db"), Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = fail
            ? "CREATE TRIGGER stop_commit BEFORE INSERT ON VisitCommit BEGIN SELECT RAISE(ABORT,'test'); END;"
            : "DROP TRIGGER stop_commit;";
        command.ExecuteNonQuery();
    }

    private static async Task InLibrary(Func<MainWindow, LibraryDatabase, string, AppLifecycle, Task> test, bool simulateCancel = false)
    {
        string root = Directory.CreateTempSubdirectory("rmm-player-").FullName;
        try
        {
            string file = Path.Combine(root, "작품 100% & 괄호 (1).cbz");
            WriteComic(file);
            var original = File.ReadAllBytes(file);
            using var db = LibraryDatabase.Open(Path.Combine(root, "test.db"));
            var deletes = new DeletionService(db, new DeletionJournal(Path.Combine(root, "journal")),
                _ => simulateCancel ? Task.FromResult(new FileDeletionResult(DeletionOutcome.Cancelled))
                    : throw new InvalidOperationException("Physical deletion is outside the test"));
            await deletes.InitializeAsync();
            var main = new MainWindow(db, deletes) { Width = 820, Height = 520 };
            int exits = 0;
            var life = new AppLifecycle(main, db, deletes, () => true, () => true, () => { }, () => exits++);
            main.Lifecycle = life;
            main.Loaded += (_, _) => main.Scans.Start();
            try
            {
                await test(main, db, file, life);
                Check(await life.ExitAsync() && exits == 1 && original.SequenceEqual(File.ReadAllBytes(file)),
                    "one terminal exit and no media changes");
            }
            finally
            {
                if (main.Viewing is { } player) await player.RequestCloseAsync();
                await main.StopScanningAsync();
                life.DisposePrivacy();
                main.Lifecycle = null;
                main.Close();
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task VerifyExplorerFilesAsync(MainWindow main, LibraryDatabase db, string file, AppLifecycle life)
    {
        var folder = WindowsPath.Normalize(Path.GetDirectoryName(file)!);
        var browser = (LibraryBrowserViewModel)main.LibraryBrowser.DataContext;
        var setup = main.FolderSetup;
        bool Send(string option, string? path = null) =>
            main.HandleLaunch(LaunchRequest.Parse([option, path ?? file])) == FolderReply.Accepted;
        bool Ready() => main.Manage.IsEnabled && main.LibraryPane.IsVisible && main.Viewing is null;
        Check(Send("--add-folder", folder.Path) && setup.IsVisible && setup.FolderPath.Text == folder.Path &&
            Equals(setup.Confirm.Content, "등록하고 스캔"), "folder addition opens registration without playback");
        Click(setup.Back);
        var video = Path.Combine(folder.Path, "다른 영상.mp4");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "silent.mp4"), video);
        Check(Send("--add-file-folder", video) && setup.Video.IsChecked == true && setup.FolderPath.Text == folder.Path,
            "file folder registration infers the video type");
        Click(setup.Back);
        Check(Send("--open-file", video), "unregistered video is admitted for review");
        await Until(() => setup.IsVisible && setup.Fields.IsEnabled, "video registration prompt");
        Check(setup.FolderPath.IsReadOnly && setup.Video.IsChecked == true && !setup.Comic.IsEnabled &&
            db.GetCategories().Count == 0, "a pending video locks the path and media type without writing");
        Click(setup.Back);
        Check(db.GetCategories().Count == 0 && main.Viewing is null, "cancelling the request leaves no registration");
        Check(Send("--favorite-file"), "new file favorite requests registration");
        await Until(() => setup.IsVisible, "comic registration prompt");
        Check(setup.Comic.IsChecked == true && !setup.Video.IsEnabled && setup.Introduction.Text.Contains("즐겨찾기"),
            "comic registration explains the pending operation");
        Click(setup.Confirm);
        await Until(() => Ready() && browser.SelectedItem?.Item.IsFavorite == true, "favorite after scan");
        var item = browser.SelectedItem!.Item;
        var category = db.GetCategories().Single();
        Check(item.Path == file && !item.IsRandomExcluded && db.GetHistory(item.Id).Count == 0 &&
            db.GetItems(category.Id).Count == 1, "registration continues with the requested comic only and never plays it");
        var access = main.LibraryBrowser.Access;
        main.LibraryBrowser.Access = new ViewingAccess(db, main.Scans, accessible: (_, _) =>
            throw new FileNotFoundException("test item moved"));
        Check(Send("--favorite-file"), "a second shell favorite is checked against the actual file");
        await Until(() => Ready() && main.LifecycleStatus.Text.Contains("test item moved"), "missing shell file");
        Check(db.GetSessionItem(item.Id).IsFavorite, "an unavailable file leaves the favorite unchanged");
        main.LibraryBrowser.Access = access;
        db.SaveSettings(new AppSettings(2));
        Check(Send("--exclude-for-period"), "period command accepted");
        await Until(() => Ready() && browser.SelectedItem?.TemporarilyExcluded == true, "period exclusion");
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Check(db.GetTemporaryExclusion(item.Id, now) is long until && until > now + 86_400_000L && until <= now + 2 * 86_400_000L &&
            db.GetHistory(item.Id).Count == 0, "Explorer respects saved days without creating history");
        Check(Send("--exclude-file"), "permanent command accepted");
        await Until(() => Ready() && browser.SelectedItem?.Item.IsRandomExcluded == true, "permanent exclusion");
        Check(Send("--exclude-for-period"), "period release accepted");
        await Until(() => Ready() && browser.SelectedItem?.TemporarilyExcluded == false, "period release");
        Check(db.GetTemporaryExclusion(item.Id, now) is null && db.GetSessionItem(item.Id).IsRandomExcluded,
            "releasing a period preserves permanent exclusion");
        Check(Send("--exclude-file"), "permanent release accepted");
        await Until(() => Ready() && browser.SelectedItem?.Item.IsRandomExcluded == false, "permanent release");
        browser.SearchText = "hidden-by-search";
        Check(Send("--manage-file"), "locate request accepted while filtered");
        await Until(() => Ready() && browser.SelectedItem?.Item.Id == item.Id, "locate exact file");
        Check(!browser.HasFilters && ReferenceEquals(main.LibraryBrowser.FileList.SelectedItem, browser.SelectedItem),
            "locate resets filters and highlights the requested row");
        Check(Send("--random-file-folder"), "file parent random launch accepted");
        await Until(() => main.Viewing?.Current?.Item.Id == item.Id && main.Viewing.SessionControls.IsEnabled, "file parent playback");
        var player = main.Viewing!;
        Check(player.FolderScope.IsVisible && !main.RandomStart.IsEnabled && !main.LibraryBrowser.ManualOpenButton.IsEnabled,
            "file parent launch scopes random and blocks overlapping sessions");
        main.Close();
        await Until(() => !main.IsVisible, "tray hide");
        Check(await player.RequestCloseAsync(), "closing playback while manager is hidden saves normally");
        await Until(() => main.Viewing is null && browser.VisibleItems.SingleOrDefault()?.LastViewedAtUtc is not null,
            "hidden manager refresh after playback");
        life.Restore();
        Check(db.GetHistory(item.Id).Count == 1 && browser.VisibleItems.Single().LastViewedAtUtc.HasValue,
            "restore displays the completed visit");

        string added = Path.Combine(folder.Path, "다음 작품.zip");
        WriteComic(added);
        CategorySource second;
        using (var lease = await main.Scans.EnterExclusiveAsync() ?? throw new InvalidOperationException("test lease"))
        {
            second = db.RegisterFolder(null, "두 번째", MediaType.Comic, folder, true);
            main.Scans.ConfigurationChanged();
        }
        await main.Scans.ScanSourceAsync(second.Id);
        Check(Send("--favorite-file"), "same file in two categories is accepted for selection");
        await Until(() => main.FileChoice.IsVisible && main.FileChoice.IsEnabled, "choose category");
        Check(main.FileCategories.Items.Count == 2 && main.FileCategories.SelectedIndex == -1 && !main.ConfirmChoice.IsEnabled &&
            !Send("--open-file"), "no implicit category or competing operation while deciding");
        Click(main.CancelChoice);
        var other = db.GetItems(second.CategoryId).Single(i => i.Path == file);
        Check(db.GetSessionItem(item.Id).IsFavorite && !other.IsFavorite, "cancel preserves each category");
        Check(Send("--favorite-file"), "choose exact category");
        await Until(() => main.FileChoice.IsVisible && main.FileChoice.IsEnabled, "second choice");
        main.FileCategories.SelectedItem = main.FileCategories.Items.Cast<LibraryDatabase.FileMatch>()
            .Single(m => m.Category.Id == second.CategoryId);
        Check(main.ChoiceFile.Text == Path.GetFileName(file) && Equals(main.ConfirmChoice.Content, "즐겨찾기 추가"),
            "a long path keeps the file name and the action on this category visible");
        Click(main.ConfirmChoice);
        await Until(() => Ready() && browser.SelectedItem?.Item.Id == other.Id, "show chosen category");
        Check(db.GetSessionItem(other.Id).IsFavorite && db.GetSessionItem(item.Id).IsFavorite &&
            db.GetHistory(other.Id).Count == 0, "only the requested category changes");

        Click(main.Manage);
        var editor = (CategoryEditorViewModel)main.CategoryEditor.DataContext;
        editor.SelectedCategory = editor.Categories.First(c => c.Id == category.Id);
        editor.CategoryName = "저장하지 않은 내용";
        Check(main.ManagementPane.IsVisible && main.ManagedRandom.IsEnabled && !Send("--favorite-file"),
            "management admits saved-category playback and protects unsaved edits");
        Click(main.ManagedRandom);
        await Until(() => main.Viewing is { SessionControls.IsEnabled: true } && main.Viewing.Categories.SelectedItems.Count == 1,
            "management random start");
        Check(((Category)main.Viewing!.Categories.SelectedItems[0]!).Id == category.Id && !main.CategoryEditor.IsEnabled,
            "management starts the selected category and holds the write lease");
        await main.Viewing.RequestCloseAsync();
        await Until(() => main.Viewing is null && main.CategoryEditor.IsEnabled, "editor restored");
        Check(editor.CategoryName == "저장하지 않은 내용" && main.ManagementPane.IsVisible, "return keeps unsaved manager fields");
    }
}
