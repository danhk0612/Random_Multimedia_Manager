using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Reflection;
using System.Diagnostics;
using System.IO;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Views;
using RandomMultimediaManager.Core;

internal static class T17LibraryBrowserVerification
{
    private static Window TestHost(LibraryBrowserView browser) => new()
    {
        Content = browser, Width = 920, Height = 600, ShowActivated = false, ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.Manual, Left = -30000, Top = -30000
    };

    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "rmm-t17-ui-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using var database = LibraryDatabase.Open(Path.Combine(root, "library.db"));
            var emptyModel = new LibraryBrowserViewModel(database);
            var welcome = new LibraryBrowserView { DataContext = emptyModel };
            ((ComboBox)welcome.FindName("CategoryPicker")).Visibility = Visibility.Collapsed;
            int addRequests = 0;
            welcome.AddFolderRequested += () => addRequests++;
            var emptyHost = TestHost(welcome);
            emptyHost.Show();
            await Wait(() => emptyModel.StatusMessage.Contains("등록된 분류"));
            var add = (Button)welcome.FindName("AddFirstFolder");
            Check(add.IsVisible && !((TextBox)welcome.FindName("Search")).IsVisible,
                "Library first launch shows folder action without inactive search controls");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(addRequests == 1, "Library first launch requests folder setup once");
            emptyModel.SetExitRequested(true);
            await emptyModel.WaitForPendingReadsAsync();
            emptyHost.Close();

            var comicCategory = new Category(Guid.NewGuid(), "A Comics", MediaType.Comic);
            var videoCategory = new Category(Guid.NewGuid(), "B Videos", MediaType.Video);
            database.SaveCategory(comicCategory);
            database.SaveCategory(videoCategory);
            MediaItem Add(string name, Category category, bool favorite)
            {
                string path = Path.Combine(root, name);
                File.WriteAllBytes(path, [1, 2, 3]);
                var file = new FileInfo(path);
                var item = new MediaItem(Guid.NewGuid(), category.Id, category.MediaType,
                    file.FullName, file.FullName.ToUpperInvariant(), file.Length, new DateTimeOffset(file.LastWriteTimeUtc).ToUnixTimeMilliseconds(),
                    favorite);
                database.ApplyObservedItems([item], []);
                if (favorite) database.SetFavorite(item.Id, true);
                return item;
            }
            var comic = Add("comic.cbz", comicCategory, false);
            var video = Add("한글 video 파일.mp4", videoCategory, true);
            var staleVideo = Add("stale selection.mp4", videoCategory, false);
            database.CommitVisit(new(Guid.NewGuid(), video.Id, 1000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(65_000)));

            var switching = new LibraryBrowserViewModel(database) { SelectedCategory = videoCategory };
            var firstRead = switching.LoadSelectedCategoryAsync();
            switching.SelectedCategory = comicCategory;
            bool staleRow = false;
            switching.VisibleItems.CollectionChanged += (_, _) =>
                staleRow |= switching.VisibleItems.Any(row => row.Item.CategoryId != comicCategory.Id);
            await Task.WhenAll(firstRead, switching.LoadSelectedCategoryAsync());
            Check(!staleRow && switching.VisibleItems.Single().Item.Id == comic.Id,
                "P2 overlapping category loads publish only the current category");

            var viewModel = new LibraryBrowserViewModel(database);
            ProcessStartInfo? explorerStart = null;
            var delayedAccessStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseDelayedAccess = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var browser = new LibraryBrowserView(start => explorerStart = start)
            {
                DataContext = viewModel,
                Access = new ViewingAccess(database, observe: (path, token) => Task.FromResult(
                    StorageObservation.Classify(path, MappingLookup.NotMapped, localDriveType: true,
                        device: "test-volume", volume: "00000001")),
                    accessible: async (path, token) =>
                    {
                        if (path == staleVideo.Path)
                        {
                            delayedAccessStarted.TrySetResult();
                            await releaseDelayedAccess.Task.WaitAsync(token);
                        }
                        _ = await Task.Run(() => File.GetAttributes(path), token);
                    })
            };
            Guid? requestedItemId = null;
            browser.ManualOpenRequested += id => requestedItemId = id;
            var host = TestHost(browser);
            host.Show();
            await Wait(() => viewModel.VisibleItems.Count == 1
                && viewModel.VisibleItems[0].Item.Id == comic.Id);

            var categoryPicker = (ComboBox)browser.FindName("CategoryPicker");
            categoryPicker.SelectedItem = viewModel.Categories.Single(category => category.Id == videoCategory.Id);
            await Wait(() => viewModel.VisibleItems.Count == 2
                && viewModel.VisibleItems.Any(item => item.Item.Id == video.Id));
            var fileList = (ListBox)browser.FindName("FileList");
            fileList.SelectedItem = viewModel.VisibleItems.Single(item => item.Item.Id == video.Id);
            await Wait(() => viewModel.SelectedItem?.Item.Id == video.Id, "T17 WPF selected-item binding");
            Check(viewModel.CanOpenSelected, "T17 WPF selected item permits opening");
            var openButton = (Button)FindButton(browser, "감상 열기");
            Check(ReferenceEquals(openButton.DataContext, viewModel), "T17 WPF open button inherits browser data context");
            await Wait(() => openButton.IsEnabled,
                "T17 WPF open button binding");
            await Wait(() => viewModel.SelectedProgressText == "00:01:05");
            Check(viewModel.SelectedItem!.FileName == "한글 video 파일.mp4"
                && viewModel.SelectedItem.LastViewedAtUtc == 1000
                && viewModel.SelectedItem.CategoryName == videoCategory.Name,
                "T17 WPF browser shows selected item information");
            ((Button)FindButton(browser, "감상 열기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(requestedItemId == video.Id, "T17 WPF manual-open command forwards the selected ItemId");
            ((Button)FindButton(browser, "탐색기에서 위치 열기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => explorerStart is not null, "T18A-5 async Explorer launch");
            Check(explorerStart is { FileName: "explorer.exe" } explorerCommand
                && explorerCommand.ArgumentList.SequenceEqual([$"/select,{video.Path}"]),
                "T18A-5 Explorer selection preserves Korean and spaces in one argument after binding verification");

            explorerStart = null;
            fileList.SelectedItem = viewModel.VisibleItems.Single(item => item.Item.Id == staleVideo.Id);
            await Wait(() => viewModel.SelectedItem?.Item.Id == staleVideo.Id);
            ((Button)FindButton(browser, "탐색기에서 위치 열기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await delayedAccessStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
            fileList.SelectedItem = viewModel.VisibleItems.Single(item => item.Item.Id == video.Id);
            await Wait(() => viewModel.SelectedItem?.Item.Id == video.Id);
            releaseDelayedAccess.TrySetResult();
            await viewModel.WaitForPendingReadsAsync();
            Check(explorerStart is null,
                "T18A-5 delayed Explorer result does not act on a selection that changed during access verification");

            // Raise routed events on this isolated host only, without global input or an actual popup.
            ListBoxItem Container(Guid id)
            {
                fileList.UpdateLayout();
                return (ListBoxItem)fileList.ItemContainerGenerator.ContainerFromItem(
                    viewModel.VisibleItems.Single(row => row.Item.Id == id));
            }
            bool OpenMenu(FrameworkElement target, bool keyboard = false)
            {
                double coordinate = keyboard ? -1 : 8;
                var args = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                    BindingFlags.Instance | BindingFlags.NonPublic, null, [target, true, coordinate, coordinate], null)!;
                target.RaiseEvent(args);
                return !args.Handled;
            }
            var menu = fileList.ContextMenu!;
            MenuItem ActionItem(string name) => menu.Items.OfType<MenuItem>().Single(item => item.Name == name);
            static void Invoke(MenuItem item) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var favorite = ActionItem("ContextFavorite");
            var excluded = ActionItem("ContextExcluded");
            var period = ActionItem("ContextPeriod");
            var folder = ActionItem("ContextFolder");
            Check(OpenMenu(Container(staleVideo.Id)) && viewModel.SelectedItem?.Item.Id == staleVideo.Id &&
                favorite.Visibility == Visibility.Collapsed && folder.Visibility == Visibility.Collapsed && period.Visibility == Visibility.Collapsed,
                "Library right-click targets the clicked row, without main-only actions in the modal picker");
            Check(!OpenMenu(fileList), "Library right-click on empty space does not reuse a previous selection");
            requestedItemId = null;
            fileList.SelectedItem = viewModel.VisibleItems.Single(row => row.Item.Id == video.Id);
            Invoke((MenuItem)menu.Items[0]);
            Check(requestedItemId is null, "Library stale popup cannot open a different item");
            fileList.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(fileList)!,
                Environment.TickCount, Key.Enter) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            Check(requestedItemId == video.Id, "Library Enter opens selected item");
            fileList.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = Control.PreviewMouseDoubleClickEvent, Source = Container(staleVideo.Id) });
            Check(requestedItemId == staleVideo.Id, "Library double-click follows the targeted row");

            var scans = new ScanCoordinator(database);
            browser.Scans = scans;
            string? folderPath = null;
            browser.FolderRandomRequested += value => folderPath = value;
            Check(OpenMenu(Container(video.Id)) && favorite.Visibility == Visibility.Visible &&
                Equals(favorite.Header, "즐겨찾기 해제") && folder.Visibility == Visibility.Visible,
                "Library main menu shows available actions and current favorite state");
            Invoke(folder);
            Check(folderPath == root, "Library folder random forwards the parent directory only");
            Invoke(excluded);
            await viewModel.WaitForPendingReadsAsync();
            Check(viewModel.SelectedItem?.Item is { IsFavorite: true, IsRandomExcluded: true } &&
                database.GetItems(videoCategory.Id).Single(x => x.Id == video.Id).IsRandomExcluded,
                "Library persists random exclusion and retains selection and favorite");
            Check(OpenMenu(fileList, keyboard: true) && Equals(excluded.Header, "영구 랜덤 제외 해제"),
                "Library keyboard menu targets selection and reflects its new flag");
            Invoke(excluded);
            await viewModel.WaitForPendingReadsAsync();
            Check(viewModel.SelectedItem?.Item.IsRandomExcluded == false, "Library restores random inclusion");
            int history = database.GetHistory(video.Id).Count;
            Check(OpenMenu(fileList, keyboard: true) && Equals(period.Header, "7일간 랜덤 제외") && period.IsEnabled,
                "Library file menu uses the saved duration");
            Invoke(period);
            await viewModel.WaitForPendingReadsAsync();
            Check(viewModel.SelectedItem is { TemporarilyExcluded: true, Item.IsRandomExcluded: false } &&
                database.GetHistory(video.Id).Count == history && OpenMenu(fileList, keyboard: true) &&
                period.Header.ToString()!.StartsWith("기간 제외 해제"), "Library timed exclusion is separate from history and permanent exclusion");
            Invoke(period);
            await viewModel.WaitForPendingReadsAsync();
            Check(viewModel.SelectedItem is { TemporarilyExcluded: false } && database.GetTemporaryExclusion(video.Id, 0) is null,
                "Library menu releases a timed exclusion without losing selection");

            // Simulate a period set seven days ago. The row is filtered out at first,
            // so an expiry timer looking only at visible rows would never restore it.
            long start = DateTimeOffset.UtcNow.AddDays(-7).AddSeconds(3).ToUnixTimeMilliseconds();
            database.SetTemporaryExclusion(video.Id, true, start);
            await viewModel.RefreshAsync();
            viewModel.SelectedExcludedFilter = viewModel.ExcludedFilters.Single(f => f.Value == false);
            Check(viewModel.VisibleItems.All(row => row.Item.Id != video.Id), "active period hides a row in the included filter");
            await Wait(() => viewModel.VisibleItems.Any(row => row.Item.Id == video.Id), "expiry refresh should restore a hidden row");
            Check(!viewModel.VisibleItems.Single(row => row.Item.Id == video.Id).TemporarilyExcluded,
                "automatic expiry refresh updates the current filter without a manual reload");
            viewModel.ResetFilters();

            viewModel.SearchText = "한글";
            viewModel.SelectedHistoryFilter = viewModel.HistoryFilters.Single(f => f.Value == true);
            viewModel.SelectedFavoriteFilter = viewModel.FavoriteFilters.Single(f => f.Value == true);
            viewModel.SelectedExcludedFilter = viewModel.ExcludedFilters.Single(f => f.Value == false);
            Check(viewModel.VisibleItems.Count == 1 && OpenMenu(Container(video.Id)), "Library combined filter");
            Invoke(favorite);
            await viewModel.WaitForPendingReadsAsync();
            Check(viewModel.VisibleItems.Count == 0 && viewModel.SelectedItem is null &&
                !database.GetItems(videoCategory.Id).Single(x => x.Id == video.Id).IsFavorite,
                "Library unfavoriting removes the row from favorites without selecting a neighbor");
            ((Button)browser.FindName("ClearFilters")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!viewModel.HasFilters && viewModel.VisibleItems.Count == 2 && viewModel.SelectedCategory == videoCategory,
                "Library reset clears all filters and preserves category");
            Check(OpenMenu(Container(video.Id)), "Library can reopen target after resetting filters");
            database.BlockDeletionRecovery(true);
            Invoke(favorite);
            await viewModel.WaitForPendingReadsAsync();
            database.BlockDeletionRecovery(false);
            Check(viewModel.SelectedItem?.Item.IsFavorite == false && database.GetHistory(video.Id).Count == 1 &&
                !database.GetItems(videoCategory.Id).Single(x => x.Id == video.Id).IsFavorite,
                "Library blocked metadata update preserves flags and history");
            browser.Scans = null;
            await scans.CloseAsync();

            File.Delete(video.Path);
            explorerStart = null;
            viewModel.ReportMessage(string.Empty);
            ((Button)FindButton(browser, "탐색기에서 위치 열기")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => !string.IsNullOrEmpty(viewModel.StatusMessage));
            Check(explorerStart is null, "T18A-5 Explorer refuses a file removed after DB indexing");

            viewModel.SetExitRequested(true);
            await viewModel.WaitForPendingReadsAsync();
            host.Close();
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static DependencyObject FindButton(DependencyObject root, string label)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is Button button && Equals(button.Content, label)) return button;
            if (child is DependencyObject node)
            {
                try { return FindButton(node, label); }
                catch (InvalidOperationException) { }
            }
        }
        throw new InvalidOperationException($"Button not found: {label}");
    }

    private static async Task Wait(Func<bool> condition, string failure = "T17 library browser UI condition")
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException(failure);
            await Task.Delay(50);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
