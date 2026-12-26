using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App;

public partial class MainWindow : Window
{
    private Media.Comic.ComicViewerWindow? comicViewer;
    private Video.VideoValidationWindow? videoValidation;
    public Viewing.ViewingWindow? Viewing { get; private set; }
    public Lifecycle.AppLifecycle? Lifecycle { get; set; }
    private readonly Data.LibraryDatabase database;
    private readonly Deletion.DeletionService deletions;
    public Scanning.ScanCoordinator Scans { get; }
    private string? launchWarning;
    private bool enteringViewing;
    private bool exitRequested;
    private Task recovery = Task.CompletedTask;

    private static string ComicTracePath => Path.Combine(Path.GetTempPath(), "RandomMultimediaManager-T08-startup.log");

    public MainWindow() : this(((App)Application.Current).Database, ((App)Application.Current).Deletions) { }

    public MainWindow(Data.LibraryDatabase database, Deletion.DeletionService deletions, Scanning.ScanCoordinator? scans = null)
    {
        this.database = database; this.deletions = deletions;
        Scans = scans ?? new(database);
        deletions.ConfirmedGeneration = Scans.ConfirmedDeletionGeneration;
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (IsVisible) HasShownManager = true; };
        var editor = new ViewModels.CategoryEditorViewModel(database, Scans);
        CategoryEditor.DataContext = editor;
        var browser = new ViewModels.LibraryBrowserViewModel(database);
        LibraryBrowser.DataContext = browser;
        RandomCategories.ItemsSource = browser.Categories;
        LibraryBrowser.CategoryPicker.Visibility = Visibility.Collapsed;
        LibraryBrowser.CategoryHeading.Visibility = Visibility.Visible;
        LibraryBrowser.ManageFolders.Visibility = Visibility.Visible;
        LibraryBrowser.ManageFolders.Click += OpenManagement;
        LibraryBrowser.CurrentRandom.Visibility = Visibility.Visible;
        LibraryBrowser.CurrentRandom.Click += StartCurrentCategory;
        UpdateRecoveryNotice();
        LibraryBrowser.Scans = Scans;
        LibraryBrowser.Access = new Sessions.ViewingAccess(database, Scans);
        LibraryBrowser.ManualOpenRequested += OpenManualItem;
        LibraryBrowser.AddFolderRequested += () => BeginFolderSetup(null);
        LibraryBrowser.FolderRandomRequested += path => RequestFolder(WindowsPath.Normalize(path), browser.SelectedCategory?.Id);
        FolderSetup.Submit += () => RunFolderTask(RegisterAndScanAsync);
        FolderSetup.Cancel += () => setupCancellation?.Cancel();
        FolderSetup.Return += () => FinishFolderSetup(false);
        FolderSetup.Edit += () => FinishFolderSetup(true);
        FolderSetup.Play += () =>
        {
            if (Blocked || setupCancellation is not null || registeredSource is not { } source) return;
            var file = pendingFile;
            FinishFolderSetup(false);
            if (file is not null) RunFolderTask(() => UseFileAsync(file, source.CategoryId));
            else StartFolderViewing(WindowsPath.Normalize(source.RootPath), [source.CategoryId]);
        };
        browser.Categories.CollectionChanged += (_, _) => UpdateCategoryActions();
        UpdateCategoryActions();
    }

    private static void TraceComicStartup(string message)
    {
        try
        {
            File.AppendAllText(ComicTracePath, $"{DateTime.Now:O} {message}{Environment.NewLine}");
        }
        catch
        {
            // Diagnostic logging must never affect application behavior.
        }
    }

    private void OpenComicViewer(object sender, RoutedEventArgs e)
    {
        if (exitRequested || Lifecycle?.BlocksNewCommands == true || Scans.IsClosing) return;
        TraceComicStartup("OpenComicViewer entered");

        if (comicViewer is not null)
        {
            TraceComicStartup("Existing viewer: before Activate");
            comicViewer.Activate();
            TraceComicStartup("Existing viewer: after Activate");
            return;
        }

        try
        {
            TraceComicStartup("Before ComicViewerWindow constructor");
            var nextViewer = new Media.Comic.ComicViewerWindow();
            TraceComicStartup("After ComicViewerWindow constructor");

            nextViewer.Owner = this;
            TraceComicStartup("After Owner assignment");

            nextViewer.Closed += (_, _) =>
            {
                TraceComicStartup("ComicViewerWindow Closed event");
                comicViewer = null;
            };
            comicViewer = nextViewer;

            TraceComicStartup("Before ComicViewerWindow.Show");
            nextViewer.Show();
            TraceComicStartup("After ComicViewerWindow.Show");
        }
        catch (Exception ex)
        {
            TraceComicStartup($"Managed exception: {ex}");
            comicViewer = null;
            MessageBox.Show(this, ex.ToString(), "만화 뷰어 시작 실패");
        }
    }

    private void BrowseCategory(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: Category category })
            LibraryBrowser.CategoryPicker.SelectedItem = category;
    }

    private void OpenManagement(object sender, RoutedEventArgs e)
    {
        if (Blocked || enteringViewing || Viewing is not null || !folderTask.IsCompleted || LibraryPane.Visibility != Visibility.Visible) return;
        if (sender == LibraryBrowser.ManageFolders && LibraryBrowser.CategoryPicker.SelectedItem is Category current)
        {
            var editor = (ViewModels.CategoryEditorViewModel)CategoryEditor.DataContext;
            editor.SelectedCategory = editor.Categories.FirstOrDefault(c => c.Id == current.Id);
        }
        LibraryPane.Visibility = Visibility.Collapsed;
        UpdateLibraryCommands();
        ManagementPane.Visibility = Visibility.Visible;
        CategoryEditor.EditorScroll.ScrollToTop();
        if (sender == LibraryBrowser.ManageFolders) CategoryEditor.SourcePath.Focus();
        else CategoryEditor.NewCategory.Focus();
    }

    private async Task ReloadLibraryAsync(Guid? preferredCategory)
    {
        var selected = RandomCategories.SelectedItems.Cast<Category>().Select(c => c.Id).ToHashSet();
        await LibraryBrowser.ReloadAsync(preferredCategory);
        if (exitRequested || Scans.IsClosing) return;
        foreach (Category category in RandomCategories.Items)
            if (category.IsEnabled && selected.Contains(category.Id)) RandomCategories.SelectedItems.Add(category);
    }

    private async void CloseManagement(object sender, RoutedEventArgs e)
    {
        if (exitRequested || Scans.IsClosing || Lifecycle?.BlocksNewCommands == true) return;
        var editor = (ViewModels.CategoryEditorViewModel)CategoryEditor.DataContext;
        BackToLibrary.IsEnabled = false;
        try
        {
            await ReloadLibraryAsync(editor.SelectedCategory?.Id ?? (LibraryBrowser.CategoryPicker.SelectedItem as Category)?.Id);
            if (exitRequested || Scans.IsClosing) return;
            ManagementPane.Visibility = Visibility.Collapsed;
            LibraryPane.Visibility = Visibility.Visible;
            UpdateLibraryCommands();
            LibraryBrowser.Search.Focus();
        }
        finally { BackToLibrary.IsEnabled = true; }
    }

    private void UpdateRecoveryNotice()
        => RecoveryNotice.Visibility = deletions.Pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void RandomSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        foreach (Category category in e.AddedItems)
            if (!category.IsEnabled) RandomCategories.SelectedItems.Remove(category);
        RandomStart.IsEnabled = Viewing is null && RandomCategories.SelectedItems.Count > 0;
        UpdateSelectionSummary();
    }

    private async void OpenViewing(object sender, RoutedEventArgs e)
    {
        var ids = RandomCategories.SelectedItems.Cast<Category>().Select(c => c.Id).ToArray();
        if (ids.Length > 0) await OpenViewingAsync(null, ids);
    }
    private async void StartManagedCategory(object sender, RoutedEventArgs e)
    {
        if (ManagementPane.IsVisible && folderTask.IsCompleted &&
            CategoryEditor.DataContext is ViewModels.CategoryEditorViewModel
                { IsScanning: false, SelectedCategory: { IsEnabled: true } category })
            await StartViewingAsync(null, [category.Id], null, fromEditor: true);
    }

    private async void OpenViewingSettings(object sender, RoutedEventArgs e) => await OpenViewingAsync(null, null);
    private async void OpenManualItem(Guid itemId) => await OpenViewingAsync(itemId, null);

    private Task OpenViewingAsync(Guid? itemId, Guid[]? categoryIds)
        => folderTask.IsCompleted ? StartViewingAsync(itemId, categoryIds, null) : Task.CompletedTask;

    private async Task StartViewingAsync(Guid? itemId, Guid[]? categoryIds, WindowsPath? folder,
        bool direct = false, bool fromEditor = false)
    {
        if (Blocked || enteringViewing) return;
        if (Viewing is not null) { ActivatePlayer(); return; }
        bool CanOpen() => !Blocked && (direct || (fromEditor ? ManagementPane.IsVisible : LibraryPane.IsVisible));
        if (!CanOpen()) return;
        enteringViewing = true;
        UpdateLibraryCommands();
        bool returnToManager = false;
        try
        {
            // Release the tracked folder command before waiting for the player to close.
            // Shutdown drains the command even when a failed save keeps the player open.
            if (folder is not null || direct) await Task.Yield();
            if (!CanOpen() || (!direct && folder is not null && !CanFinishFolderRequest())) return;
            if (!Scans.Completion.IsCompleted) ScanWait.Visibility = Visibility.Visible;
            using var admission = await Scans.EnterExclusiveAsync();
            ScanWait.Visibility = Visibility.Collapsed;
            if (!CanOpen() || (!direct && folder is not null && !CanFinishFolderRequest())) return;
            if (admission is null)
            {
                ReportLaunchError("진행 중인 작업이 끝난 뒤 감상을 다시 시작하세요.");
                return;
            }

            var player = new Viewing.ViewingWindow(database, deletions, itemId,
                new Sessions.ViewingAccess(database, Scans), categoryIds, folder);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            player.Closed += (_, _) => closed.TrySetResult();
            Viewing = player;
            if (!HasShownManager) player.ReturnButton.Content = "‹ 관리 화면으로";
            if (launchWarning is not null) player.ShowLaunchWarning(launchWarning);
            try
            {
                // A top-level window stays visible when the user minimizes or hides the manager.
                // Hold the scan lease until a successful Leave really closes this window.
                player.Show();
                enteringViewing = false;
                UpdateLibraryCommands();
                await closed.Task;
                returnToManager = player.ReturnRequested;
            }
            finally { Viewing = null; UpdateRecoveryNotice(); }
        }
        catch (Exception ex) { ReportLaunchError(ex.Message); }
        finally
        {
            ScanWait.Visibility = Visibility.Collapsed;
            enteringViewing = false;
            UpdateLibraryCommands();
        }
        if (exitRequested) return;
        // A failed application exit keeps scans closed. Once the player has saved
        // successfully a direct session must still complete shutdown or expose recovery.
        if (Scans.IsClosing)
        {
            if (!HasShownManager && Lifecycle is { State: RandomMultimediaManager.App.Lifecycle.LifecycleState.ExitBlocked } retry &&
                !await retry.ExitAsync() && !retry.IsPrivacyHidden) ShowManager();
            return;
        }
        if (returnToManager && !Blocked) ShowManager();
        if (!HasShownManager && Lifecycle is { } lifecycle)
        {
            if (!await lifecycle.ExitAsync() && !lifecycle.IsPrivacyHidden) ShowManager();
            return;
        }
        if (!Scans.IsClosing && HasShownManager && LibraryPane.Visibility == Visibility.Visible)
            await LibraryBrowser.RefreshAsync();
    }

    internal bool HasShownManager { get; private set; }

    internal void ShowManager()
    {
        if (Lifecycle?.IsPrivacyHidden == true || Lifecycle?.State is RandomMultimediaManager.App.Lifecycle.LifecycleState.Closing or RandomMultimediaManager.App.Lifecycle.LifecycleState.Exited)
            return;
        if (!IsVisible) Show();
        Lifecycle?.ManagerShown();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    internal void ActivatePlayer()
    {
        if (Viewing is not { } player || Lifecycle?.IsPrivacyHidden == true) return;
        if (player.WindowState == WindowState.Minimized) player.WindowState = WindowState.Normal;
        player.Activate();
        foreach (Window child in player.OwnedWindows)
            if (child.IsVisible) child.Activate();
    }

    private void ReportLaunchError(string message)
    {
        if (exitRequested || Scans.IsClosing) return;
        ShowLifecycleError(message);
        if (!IsVisible && !Blocked) ShowManager();
    }

    private void OpenVideoValidation(object sender, RoutedEventArgs e)
    {
        if (exitRequested || Lifecycle?.BlocksNewCommands == true || Scans.IsClosing) return;
        if (videoValidation is not null) { videoValidation.Activate(); return; }
        videoValidation = new Video.VideoValidationWindow { Owner = this };
        videoValidation.Closed += (_, _) => videoValidation = null;
        videoValidation.Show();
    }

    public void SetExitRequested(bool value)
    {
        exitRequested = value;
        if (value) CancelUpdate();
        if (value) { setupCancellation?.Cancel(); deletions.BeginClosing(); _ = Scans.CloseAsync(); }
        MainContent.IsEnabled = !value;
        if (LibraryBrowser.DataContext is ViewModels.LibraryBrowserViewModel browser)
            browser.SetExitRequested(value || Scans.IsClosing);
        CategoryEditor.IsEnabled = LibraryBrowser.IsEnabled = !value && !Scans.IsClosing;
        if (value) Viewing?.BeginApplicationClosing();
        else Viewing?.SetExitRequested(false);
        if (comicViewer is not null) comicViewer.IsEnabled = !value && !Scans.IsClosing;
        if (videoValidation is not null) videoValidation.IsEnabled = !value && !Scans.IsClosing;
    }
    public async Task StopScanningAsync()
    {
        if (!Scans.Completion.IsCompleted || !folderTask.IsCompleted)
            ShowLifecycleError("폴더 확인과 스캔이 끝나면 종료합니다. 복원 키나 트레이를 사용할 수 있습니다.");
        await Scans.CloseAsync();
        await deletions.DrainAsync();
        if (CategoryEditor.DataContext is ViewModels.CategoryEditorViewModel editor)
        {
            editor.CancelScan();
            await editor.ScanCompletion;
        }
        await recovery;
        await folderTask;
        if (LibraryBrowser.DataContext is ViewModels.LibraryBrowserViewModel browser)
            await browser.WaitForPendingReadsAsync();
    }
    public async Task CloseAuxiliaryWindowsAsync()
    {
        if (comicViewer is { } comic) await comic.ShutdownAsync();
        if (videoValidation is { } video) await video.ShutdownAsync();
    }
    internal void ShowLaunchWarning(string message)
    {
        launchWarning = message;
        ShowLifecycleError(message);
        Viewing?.ShowLaunchWarning(message);
    }

    public void ShowLifecycleError(string message) => LifecycleStatus.Text = message;
    private async void ExitApplication(object sender, RoutedEventArgs e)
    { if (Lifecycle is not null) await Lifecycle.ExitAsync(); }
    private async void RecoverDeletion(object sender, RoutedEventArgs e)
    {
        if (exitRequested || Lifecycle?.BlocksNewCommands == true || !recovery.IsCompleted) return;
        async Task Recover()
        {
            await System.Windows.Threading.Dispatcher.Yield();
            if (exitRequested || Lifecycle?.BlocksNewCommands == true) return;
            if (Scans.IsClosing)
            {
                await Scans.CloseAsync();
                if (!database.IsDisposed) await Deletion.DeletionDialogs.RecoverAsync(deletions, this);
            }
            else
            {
                using var admission = await Scans.EnterExclusiveAsync();
                if (admission is not null) await Deletion.DeletionDialogs.RecoverAsync(deletions, this);
            }
        }
        recovery = Recover();
        try { await recovery; }
        catch (Exception ex) { ShowLifecycleError(ex.Message); }
        finally { UpdateRecoveryNotice(); }
    }
    protected override void OnClosing(CancelEventArgs e)
    {
        if (Lifecycle is { State: not RandomMultimediaManager.App.Lifecycle.LifecycleState.Exited })
        {
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(Lifecycle.HideMain));
        }
        base.OnClosing(e);
    }
}
