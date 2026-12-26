using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RandomMultimediaManager.App;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Deletion;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Views;
using RandomMultimediaManager.Core;
using SkiaSharp;

internal static partial class FolderWorkflowVerification
{
    private static void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        Console.WriteLine($"PASS folder: {message}");
    }

    private static async Task Until(Func<bool> ready, string step)
    {
        var end = DateTime.UtcNow.AddSeconds(30);
        while (!ready())
        {
            if (DateTime.UtcNow >= end) throw new TimeoutException(step);
            await Task.Delay(25);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    // Raise a real WPF drop event on this window only. No mouse, clipboard or shell interaction.
    private static DragDropEffects Drop(MainWindow main, DragDropEffects allowed, params string[] paths)
    {
        var data = new DataObject(DataFormats.FileDrop, paths);
        var constructor = typeof(DragEventArgs).GetConstructor(
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null,
            [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)!;
        var args = (DragEventArgs)constructor.Invoke([data, DragDropKeyStates.None, allowed, main.LibraryPane, new Point(10, 10)]);
        args.RoutedEvent = DragDrop.PreviewDropEvent;
        main.LibraryPane.RaiseEvent(args);
        return args.Effects;
    }

    private static async Task VerifyLaunchAsync()
    {
        var path = WindowsPath.Normalize(@"C:\테스트 & 100%\작품 1");
        var manager = LaunchRequest.Parse([]);
        var play = LaunchRequest.Parse([], playerEntry: true);
        var random = LaunchRequest.Parse(["--random-folder", path.Path + @"\."]);
        Check(manager.Action == LaunchAction.Manager && play.Action == LaunchAction.Player &&
            LaunchRequest.Parse(["--player"]) == play && random == new LaunchRequest(LaunchAction.RandomFolder, path),
            "ordinary launch and quoted folder argument");
        foreach (var invalid in new[] { new[] { "--random-folder" }, new[] { "--random-folder", "relative" },
                     new[] { "--random-folder", @"\\?\C:\work" }, new[] { "--random-folder", "a", "b" },
                     new[] { "--bad", path.Path }, new[] { "--open-file", path.Path + @"\a.exe" },
                     new[] { "--favorite-file", @"C:\a.mkv", @"D:\b.mkv" }, new[] { "--exclude-for-period", @"..\a.mkv" } })
        {
            try { LaunchRequest.Parse(invalid); throw new InvalidOperationException("Invalid folder accepted"); }
            catch (ArgumentException) { }
        }
        var name = $"RmmTest-{Guid.NewGuid():N}";
        var server = new FolderLaunch(name);
        LaunchRequest? received = null;
        Task loop = server.ListenAsync(p =>
        {
            received = p;
            return p == manager ? FolderReply.Hidden
                : p.Action == LaunchAction.RandomFolder && p.Target != path ? FolderReply.Busy : FolderReply.Accepted;
        });
        try
        {
            try { using var duplicate = new FolderLaunch(name); throw new InvalidOperationException("Two receivers"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Check(await FolderLaunch.SendAsync(name, manager) == FolderReply.Hidden, "ordinary launch respects privacy");
            Check(await FolderLaunch.SendAsync(name, random) == FolderReply.Accepted && received == random, "another launcher forwards the exact path");
            Check(await FolderLaunch.SendAsync(name, LaunchRequest.Parse(["--random-folder", @"D:\"])) == FolderReply.Busy,
                "a busy receiver does not admit a second visit");
            Check(await FolderLaunch.SendAsync(name, play) == FolderReply.Accepted && received == play,
                "player activation stays distinct from manager activation");
            var file = path.Path + @"\여름 1.MP4";
            Check(LaunchRequest.Parse([file], playerEntry: true) == LaunchRequest.Parse(["--open-file", file]),
                "player accepts an explicit supported file");
            foreach (string option in new[] { "--add-folder", "--open-file", "--random-file-folder", "--manage-file",
                         "--add-file-folder", "--favorite-file", "--exclude-for-period", "--exclude-file" })
            {
                var request = LaunchRequest.Parse([option, option == "--add-folder" ? path.Path : file]);
                Check(await FolderLaunch.SendAsync(name, request) == FolderReply.Accepted && received == request,
                    $"exact IPC action and Unicode target for {option}");
            }
            foreach (var invalid in new byte[][] { [0], [0,255], [0,(byte)LaunchAction.FavoriteFile,0xff] })
            {
                using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(3000);
                await client.WriteAsync(BitConverter.GetBytes(invalid.Length));
                await client.WriteAsync(invalid);
                var response = new byte[1];
                await client.ReadExactlyAsync(response);
                Check(response[0] == (byte)FolderReply.Invalid, "invalid command frame is rejected");
            }
            foreach (var fragment in new byte[][] { [1], [6, 0, 0, 0, 65], [255, 255, 255, 255] })
            {
                using var abandoned = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await abandoned.ConnectAsync(3000);
                await abandoned.WriteAsync(fragment);
            }
            Check(await FolderLaunch.SendAsync(name, random) == FolderReply.Accepted,
                "an abandoned launch does not break subsequent requests");
        }
        finally
        {
            server.Dispose();
            await loop.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static void WriteComic(string file)
    {
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        using var bitmap = new SKBitmap(96, 120);
        for (int i = 1; i <= 2; i++)
        {
            bitmap.Erase(i == 1 ? SKColors.Teal : SKColors.AliceBlue);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            using var output = zip.CreateEntry($"{i}.png").Open();
            data.SaveTo(output);
        }
    }

    private static async Task VerifyReattachmentAsync(MainWindow main, CategoryEditorViewModel editor,
        LibraryBrowserViewModel browser, Category current)
    {
        // An explicit return from management must still reload newly saved categories.
        Click(main.Manage);
        editor.BeginNewCategory();
        editor.CategoryName = "00 영상";
        editor.CategoryMediaType = MediaType.Video;
        Check((await editor.EditAsync(editor.SaveCategory)).Success, "add a category before the current one");
        editor.SelectedCategory = editor.Categories.Single(c => c.Id == current.Id);
        Click(main.BackToLibrary);
        await Until(() => main.LibraryPane.IsVisible, "reload categories after editing");
        Check(browser.Categories.Count == 2 && browser.Categories[1].Id == current.Id &&
            browser.SelectedCategory?.Id == current.Id && browser.VisibleItems.Count == 2,
            "management reload adds the new category and returns to the second category");

        var view = main.LibraryBrowser;
        var first = browser.Categories[0];
        main.RandomCategories.SelectedItems.Add(first);
        view.FileList.SelectedIndex = 1;
        await browser.WaitForPendingReadsAsync();
        var rowId = browser.VisibleItems[1].Item.Id;
        bool SelectionMatches() => browser.SelectedCategory?.Id == current.Id &&
            (view.CategoryPicker.SelectedItem as Category)?.Id == current.Id &&
            browser.VisibleItems.Count == 2 && browser.VisibleItems.All(row => row.Item.CategoryId == current.Id) &&
            browser.SelectedItem?.Item.Id == rowId && (view.FileList.SelectedItem as LibraryFileRow)?.Item.Id == rowId &&
            main.RandomCategories.SelectedItems.Cast<Category>().Select(c => c.Id).ToHashSet().SetEquals([first.Id, current.Id]);
        Check(SelectionMatches(), "second category, second row and both checks are selected before detaching");

        var content = main.Content;
        main.Content = null;
        try { await Until(() => !view.IsLoaded, "detach library from the WPF tree"); }
        finally { main.Content = content; }
        await Until(() => view.IsLoaded, "reattach library to the WPF tree");
        await browser.WaitForPendingReadsAsync();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(SelectionMatches(), "reattaching the library preserves the category, selected file and both checks");
    }

    internal static async Task Run()
    {
        ExplorerMenuVerification.Run();
        await VerifyLaunchAsync();
        await VerifyPlayerLaunchesAsync();
        string root = Directory.CreateTempSubdirectory("rmm-folder-").FullName;
        try
        {
            using var db = LibraryDatabase.Open(Path.Combine(root, "library.db"));
            var deletes = new DeletionService(db, new DeletionJournal(Path.Combine(root, "journal")),
                _ => throw new InvalidOperationException("Never delete media in this test"));
            await deletes.InitializeAsync();
            var main = new MainWindow(db, deletes) { Width = 820, Height = 520 };
            var setup = main.FolderSetup;
            var browser = (LibraryBrowserViewModel)main.LibraryBrowser.DataContext;
            var folder = WindowsPath.Normalize(Directory.CreateDirectory(Path.Combine(root, "여름 & 100%")).FullName);
            var other = Directory.CreateDirectory(Path.Combine(root, "다른 폴더")).FullName;
            var archive = Path.Combine(folder.Path, "책.cbz");
            WriteComic(archive);
            var original = File.ReadAllBytes(archive);
            try
            {
                main.Show();
                main.Scans.Start();
                await Until(() => main.LibraryBrowser.AddFirstFolder.IsVisible, "first setup");
                Click(main.LibraryBrowser.AddFirstFolder);
                Check(setup.IsVisible && !main.AddFolder.IsEnabled, "empty state leads to folder setup");
                setup.FolderPath.Text = $"\"{folder.Path}\"";
                Check(setup.CategoryName.Text == "여름 & 100%" && setup.ReadDraft().Folder == folder,
                    "Copy as path quotes are accepted and the folder name is suggested");
                setup.CategoryName.Text = "나의 책";
                setup.FolderPath.Text = other;
                Check(setup.CategoryName.Text == "나의 책", "a custom category name survives path editing");
                setup.FolderPath.Text = Path.Combine(root, "없는 폴더");
                Click(setup.Confirm);
                await Until(() => setup.Fields.IsEnabled && setup.Status.Text.Contains("열 수 없습니다"), "unavailable folder");
                Check(db.GetCategories().Count == 0 && setup.CategoryName.Text == "나의 책",
                    "an invalid path leaves the draft editable and database empty");
                void CancelWhenReady(object sender, DependencyPropertyChangedEventArgs e)
                {
                    if (setup.CancelScan.IsVisible) Click(setup.CancelScan);
                }
                setup.CancelScan.IsVisibleChanged += CancelWhenReady;
                Click(setup.Confirm);
                await Until(() => setup.Fields.IsEnabled && setup.Status.Text.Contains("중지"), "cancel at path check");
                setup.CancelScan.IsVisibleChanged -= CancelWhenReady;
                Check(db.GetCategories().Count == 0, "cancel takes precedence over path failure and leaves no registration");
                Click(setup.Back);
                Check(db.GetCategories().Count == 0, "leaving setup creates nothing");
                Check(Drop(main, DragDropEffects.Move, folder.Path) == DragDropEffects.None && main.Manage.IsEnabled,
                    "move-only drops are rejected");
                Drop(main, DragDropEffects.Copy, folder.Path, other);
                Check(main.LifecycleStatus.Text.Contains("하나") && !setup.IsVisible, "multiple folders require a single choice");
                Drop(main, DragDropEffects.Copy, archive);
                await Until(() => main.LifecycleStatus.Text.Contains("개별 파일") && main.Manage.IsEnabled, "file drop");
                Check(!setup.IsVisible && db.GetCategories().Count == 0, "a dropped file is not a folder");
                Check(Drop(main, DragDropEffects.Copy | DragDropEffects.Move, folder.Path) == DragDropEffects.None,
                    "a folder drop never asks Explorer to move data");
                await Until(() => setup.IsVisible, "drop review");
                Check(setup.FolderPath.Text == folder.Path && setup.Confirm.Content.Equals("등록하고 스캔") &&
                    db.GetCategories().Count == 0, "a drop offers review, without autoplay or registration");
                Click(setup.Back);
                Check(main.RequestFolder(folder), "path is admitted before hiding");
                main.Hide();
                await Until(() => main.LifecycleStatus.Text.Contains("취소") && main.Manage.IsEnabled, "hidden folder request cancelled");
                main.Show();
                Check(!setup.IsVisible && db.GetCategories().Count == 0, "a hidden request cannot open a prompt after restore");
                Check(main.RequestFolder(folder), "unregistered path accepted for review");
                Click(main.Manage);
                Click(main.ViewingSettings);
                Click(main.LibraryBrowser.AddFirstFolder);
                Check(!main.Manage.IsEnabled && !main.ViewingSettings.IsEnabled && !setup.IsVisible &&
                      !main.ManagementPane.IsVisible && !main.RequestFolder(folder),
                    "commands cannot replace a pending folder lookup");
                await Until(() => setup.IsVisible, "registration prompt");
                Check(db.GetCategories().Count == 0 && setup.FolderPath.Text == folder.Path &&
                    !main.RequestFolder(folder), "no implicit save or interruption during registration");
                Click(setup.Confirm);
                await Until(() => main.Viewing?.Current is not null, "initial folder viewing: " + setup.Status.Text);
                var category = db.GetCategories().Single();
                var item = db.GetItems(category.Id).Single();
                Check(main.Viewing!.Current!.Item.Path == archive && main.Viewing.FolderScope.IsVisible &&
                    db.GetHistory(item.Id).Count == 0 && !main.RequestFolder(folder), "live CBZ, scope, pending and busy state");
                var playing = main.Viewing;
                Check(playing.Owner is null && main.LibraryPane.IsEnabled && main.LibraryBrowser.Search.IsEnabled,
                    "the manager can browse while the player owns the session");
                main.LibraryBrowser.Search.Text = "no match";
                Check(browser.VisibleItems.Count == 0 && playing.Current!.Item.Id == item.Id,
                    "filtering the library leaves the playing item alone");
                main.LibraryBrowser.Search.Clear();
                main.Hide();
                Check(playing.IsVisible && !main.IsVisible && db.GetHistory(item.Id).Count == 0,
                    "hiding the manager does not interrupt playback or commit a visit");
                main.Show();
                await playing.RequestCloseAsync();
                await Until(() => main.Viewing is null && main.IsEnabled, "return from viewing");
                Check(db.GetHistory(item.Id).Count == 1 && browser.SelectedCategory?.Id == category.Id,
                    "leaving commits exactly one history entry in the registered category");
                using (var admission = await main.Scans.EnterExclusiveAsync())
                {
                    Check(admission is not null && main.RequestFolder(folder), "intervening exclusive work acquired");
                    await Until(() => main.LifecycleStatus.Text.Contains("다시 시작") && main.Manage.IsEnabled, "busy feedback");
                    Check(main.Viewing is null, "a busy viewer admission reports the result without starting");
                }
                Check(main.RequestFolder(folder), "registered folder starts directly");
                await Until(() => main.Viewing?.Status.Text.Contains("후보") == true, "recent exclusion");
                Check(main.Viewing!.Current is null && db.GetHistory(item.Id).Count == 1, "no fallback when all files are recent");
                await main.Viewing.RequestCloseAsync();
                await Until(() => main.Viewing is null, "return after exhaustion");
                main.RandomCategories.SelectedItems.Add(category);
                Click(main.AddFolder);
                setup.FolderPath.Text = other;
                setup.Destination.SelectedIndex = 1;
                Click(setup.Confirm);
                await Until(() => setup.Manage.IsVisible, "empty folder retry");
                Check(db.GetCategories().Count == 1 && db.GetSources(category.Id).Count == 2,
                    "empty folder stays registered in an existing category");
                WriteComic(Path.Combine(other, "다른 책.zip"));
                Click(setup.Confirm);
                await Until(() => main.LibraryPane.IsVisible && browser.VisibleItems.Count == 2, "rescan registered source");
                Check(db.GetSources(category.Id).Count == 2 && main.RandomCategories.SelectedItems.Count == 1,
                    "retry keeps check state and never creates a duplicate source");
                Click(main.AddFolder);
                setup.FolderPath.Text = other;
                setup.Destination.SelectedIndex = 1;
                setup.Recursive.IsChecked = false;
                Click(setup.Confirm);
                await Until(() => setup.Manage.IsVisible, "duplicate folder with different recursion");
                Check(setup.Recursive.IsChecked == true && setup.Status.Text.Contains("기존 설정") &&
                    db.GetSources(category.Id).Single(s => s.RootPath == other).IncludeSubdirectories,
                    "duplicate registration explains and preserves existing recursion");
                Click(setup.Manage);
                var editor = (CategoryEditorViewModel)main.CategoryEditor.DataContext;
                Check(main.ManagementPane.IsVisible && editor.SelectedSource?.RootPath == other,
                    "manage takes the user to the exact existing source");
                Click(main.BackToLibrary);
                await Until(() => main.LibraryPane.IsVisible, "return from duplicate source management");
                Check(main.RandomStart.IsEnabled && main.RandomCategories.SelectedItems.Count == 1 &&
                    main.SelectionSummary.Text == category.Name, "restored summary shows checked names after leaving management");
                await VerifyReattachmentAsync(main, editor, browser, category);
                Check(File.ReadAllBytes(archive).SequenceEqual(original), "source media unchanged");
            }
            finally
            {
                if (main.Viewing is { } view) await view.RequestCloseAsync();
                await main.StopScanningAsync();
                main.Close();
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
