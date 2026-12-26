using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Views;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App;

public sealed class SameCategoryConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type type, object parameter, CultureInfo culture)
        => values is [Guid id, Guid current] && id == current;

    public object[] ConvertBack(object value, Type[] types, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public partial class MainWindow
{
    private CategorySource? registeredSource;
    private bool playAfterScan;
    private Task folderTask = Task.CompletedTask;
    private CancellationTokenSource? setupCancellation;
    private bool Blocked => exitRequested || Scans.IsClosing || Lifecycle?.BlocksNewCommands == true;
    private bool CanStartFolder => !Blocked && !enteringViewing && Viewing is null && IsEnabled &&
        LibraryPane.Visibility == Visibility.Visible && folderTask.IsCompleted &&
        CategoryEditor.DataContext is CategoryEditorViewModel { IsScanning: false };

    private void UpdateLibraryCommands()
    {
        bool available = LibraryPane.Visibility == Visibility.Visible && !enteringViewing && folderTask.IsCompleted;
        LibraryPane.IsEnabled = available;
        FileChoice.IsEnabled = folderTask.IsCompleted;
        LibraryBrowser.SetPlayerOpen(Viewing is not null);
        RandomStart.IsEnabled = Viewing is null && RandomCategories.SelectedItems.Count > 0;
        Manage.IsEnabled = AddFolder.IsEnabled = available && Viewing is null;
        ViewingSettings.IsEnabled = available;
        ViewingSettings.Content = Viewing is null ? "감상 설정" : "감상 창 보기";
        PlayerNotice.Visibility = Viewing is null ? Visibility.Collapsed : Visibility.Visible;
        if (!available || Viewing is not null) CancelUpdate();
        CategoryEditor.IsEnabled = !exitRequested && !Scans.IsClosing && !enteringViewing && Viewing is null;
        ManagedRandom.Visibility = Viewing is null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateCategoryActions()
    {
        bool any = RandomCategories.Items.Count > 0;
        Sidebar.Visibility = RandomBar.Visibility = AddFolder.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var selected = RandomCategories.SelectedItems.Cast<Category>();
        SelectionSummary.Text = RandomCategories.SelectedItems.Count == 0 ? "랜덤으로 볼 분류를 왼쪽에서 체크하세요."
            : string.Join("  /  ", selected.Select(c => c.Name));
    }

    private void LibraryDragOver(object sender, DragEventArgs e)
    {
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = CanStartFolder && e.AllowedEffects.HasFlag(DragDropEffects.Copy)
                ? DragDropEffects.Copy : DragDropEffects.None;
        }
        catch (ExternalException) { e.Effects = DragDropEffects.None; }
        e.Handled = true;
    }

    private void LibraryDrop(object sender, DragEventArgs e)
    {
        string path;
        try
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Handled = true;
            e.Effects = DragDropEffects.None; // Read the path only. Never move the source.
            if (!CanStartFolder || !e.AllowedEffects.HasFlag(DragDropEffects.Copy)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths || string.IsNullOrWhiteSpace(paths[0]))
            {
                ShowLifecycleError("한 번에 폴더 하나를 놓으세요.");
                return;
            }
            path = paths[0];
        }
        catch (ExternalException)
        {
            e.Handled = true;
            e.Effects = DragDropEffects.None;
            ShowLifecycleError("폴더 경로를 읽을 수 없습니다. 폴더 추가에서 선택하세요.");
            return;
        }
        RunFolderTask(async () =>
        {
            var folder = WindowsPath.Normalize(path);
            if (!await Task.Run(() => Directory.Exists(folder.Path)))
            {
                ShowLifecycleError("접근할 수 있는 폴더를 놓으세요. 개별 파일은 폴더에 담아 등록합니다.");
                return;
            }
            if (CanFinishFolderRequest()) BeginFolderSetup(folder, play: false);
        });
    }

    private void CheckAll(object sender, RoutedEventArgs e)
    {
        foreach (Category category in RandomCategories.Items)
            if (category.IsEnabled && !RandomCategories.SelectedItems.Contains(category))
                RandomCategories.SelectedItems.Add(category);
    }

    private void ClearChecks(object sender, RoutedEventArgs e) => RandomCategories.UnselectAll();

    private async void StartCurrentCategory(object sender, RoutedEventArgs e)
    {
        if (LibraryBrowser.CategoryPicker.SelectedItem is Category { IsEnabled: true } current)
            await OpenViewingAsync(null, [current.Id]);
    }

    private void MainKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control || !LibraryBrowser.Search.IsVisible || Blocked) return;
        e.Handled = true;
        LibraryBrowser.Search.Focus();
        LibraryBrowser.Search.SelectAll();
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e) => BeginFolderSetup(null);

    private void BeginFolderSetup(WindowsPath? folder, bool play = true,
        MediaType? preferredType = null, LaunchRequest? file = null)
    {
        if (Blocked || enteringViewing || Viewing is not null || LibraryPane.Visibility != Visibility.Visible) return;
        if (folder is null && !CanStartFolder)
        {
            ShowLifecycleError("진행 중인 작업이 끝난 뒤 폴더를 추가하세요.");
            return;
        }
        pendingFile = file;
        playAfterScan = folder is not null && play;
        registeredSource = null;
        LibraryPane.Visibility = Visibility.Collapsed;
        UpdateLibraryCommands();
        FolderSetup.Visibility = Visibility.Visible;
        FolderSetup.Begin(((CategoryEditorViewModel)CategoryEditor.DataContext).Categories, folder, playAfterScan, preferredType,
            file is null ? null : $"‘{Path.GetFileName(file.Target!.Path)}’ · {FileActionLabel(file.Action)}");
    }

    private void FinishFolderSetup(bool edit)
    {
        if (Blocked || setupCancellation is not null) return;
        pendingFile = null;
        FolderSetup.Visibility = Visibility.Collapsed;
        LibraryPane.Visibility = Visibility.Visible;
        UpdateLibraryCommands();
        if (edit && registeredSource is { } source)
        {
            OpenManagement(Manage, new RoutedEventArgs());
            var editor = (CategoryEditorViewModel)CategoryEditor.DataContext;
            editor.SelectedCategory = editor.Categories.FirstOrDefault(c => c.Id == source.CategoryId);
            editor.SelectedSource = editor.Sources.FirstOrDefault(s => s.Id == source.Id);
        }
        else if (LibraryBrowser.Search.IsVisible) LibraryBrowser.Search.Focus();
        else LibraryBrowser.AddFirstFolder.Focus();
    }

    // Track all reads/writes through shutdown. The player has its own exit/retry boundary.
    private async void RunFolderTask(Func<Task> action)
    {
        if (Blocked || !folderTask.IsCompleted) return;
        var work = folderTask = RunAsync();
        UpdateLibraryCommands();
        if (LibraryPane.IsVisible && await Task.WhenAny(work, Task.Delay(250)) != work && work == folderTask)
            FolderWait.Visibility = Visibility.Visible;
        await work;
        if (work == folderTask)
        {
            FolderWait.Visibility = Visibility.Collapsed;
            UpdateLibraryCommands();
            if (FileChoice.IsVisible && !Blocked) FileCategories.Focus();
        }

        async Task RunAsync()
        {
            await Task.Yield();
            if (Blocked)
            {
                if (Lifecycle?.IsPrivacyHidden == true) ShowLifecycleError("폴더 요청이 취소되었습니다. 다시 시도하세요.");
                return;
            }
            try { await action(); }
            catch (Exception ex)
            {
                if (exitRequested || Scans.IsClosing) return;
                if (FolderSetup.Visibility == Visibility.Visible)
                    FolderSetup.ShowResult((registeredSource is null ? "" : "등록된 폴더입니다. ") + ex.Message, registeredSource is not null);
                else ReportLaunchError("요청을 처리하지 못했습니다. " + ex.Message);
            }
        }
    }

    private async Task RegisterAndScanAsync()
    {
        if (FolderSetup.Visibility != Visibility.Visible) return;
        using var cancellation = new CancellationTokenSource();
        setupCancellation = cancellation;
        var token = cancellation.Token;
        try
        {
            if (registeredSource is null)
            {
                var draft = FolderSetup.ReadDraft();
                if (pendingFile?.Target is { } target && (draft.Type != FileType(target) ||
                    draft.Folder.PathKey != WindowsPath.Normalize(Path.GetDirectoryName(target.Path)!).PathKey))
                    throw new InvalidOperationException("선택한 파일의 폴더와 종류를 확인하세요.");
                FolderSetup.ShowBusy("폴더를 확인하고 있습니다.");
                bool exists = await Task.Run(() => Directory.Exists(draft.Folder.Path));
                if (Blocked || token.IsCancellationRequested)
                {
                    FolderSetup.ShowResult("폴더 등록을 중지했습니다. 다시 시도하세요.", false);
                    return;
                }
                if (!exists)
                    throw new IOException("폴더를 찾거나 열 수 없습니다. 경로와 접근 권한을 확인하세요.");
                using var admission = await Scans.EnterExclusiveAsync();
                if (admission is null || Blocked || token.IsCancellationRequested)
                {
                    FolderSetup.ShowResult("폴더 등록을 중지했습니다. 다시 시도하세요.", false);
                    return;
                }
                registeredSource = database.RegisterFolder(draft.CategoryId, draft.Name, draft.Type, draft.Folder, draft.Recursive);
                Scans.ConfigurationChanged();
                CategoryEditor.DataContext = new CategoryEditorViewModel(database, Scans);
                if (registeredSource.IncludeSubdirectories != draft.Recursive)
                {
                    // AddSource preserves the policy of a previously registered path.
                    FolderSetup.Recursive.IsChecked = registeredSource.IncludeSubdirectories;
                    string mode = registeredSource.IncludeSubdirectories ? "포함합니다" : "포함하지 않습니다";
                    FolderSetup.ShowResult($"이미 등록된 폴더입니다. 기존 설정은 하위 폴더를 {mode}. 변경하려면 분류 관리를 여세요.", true);
                    return;
                }
            }
            var source = registeredSource;
            FolderSetup.ShowBusy("폴더를 등록했습니다. 파일을 스캔하고 있습니다.");
            var result = await Scans.ScanSourceAsync(source.Id, token);
            if (exitRequested || Scans.IsClosing) return;
            ((LibraryBrowserViewModel)LibraryBrowser.DataContext).ResetFilters();
            await ReloadLibraryAsync(source.CategoryId);
            if (exitRequested || Scans.IsClosing) return;
            if (result.Status == LibraryScanStatus.Cancelled || token.IsCancellationRequested)
            {
                FolderSetup.ShowResult("폴더는 등록되었습니다. 스캔을 취소했습니다.", true);
                return;
            }
            if (result.WarningCount != 0 || result.PresentCount == 0)
            {
                string reason = result.Warnings.FirstOrDefault() ?? "선택한 종류의 파일이 없습니다. 분류와 하위 폴더 설정을 확인하세요.";
                FolderSetup.ShowResult($"등록 완료 · 파일 {result.PresentCount}개. {reason}", true, result.PresentCount > 0);
                return;
            }
            setupCancellation = null;
            FolderSetup.ShowResult($"스캔 완료 · 파일 {result.PresentCount}개", true, true);
            if (Blocked) return;
            var file = pendingFile;
            FinishFolderSetup(false);
            if (file is not null)
            {
                if (CanFinishFolderRequest()) await UseFileAsync(file, source.CategoryId);
                return;
            }
            ShowLifecycleError($"‘{((LibraryBrowserViewModel)LibraryBrowser.DataContext).SelectedCategory?.Name}’에서 파일 {result.PresentCount}개를 찾았습니다.");
            if (playAfterScan && CanFinishFolderRequest())
                StartFolderViewing(WindowsPath.Normalize(source.RootPath), [source.CategoryId]);
        }
        finally { setupCancellation = null; }
    }

    private void ChooseRandomFolder(object sender, RoutedEventArgs e)
    {
        if (CanStartFolder && FolderSetupView.ChooseDirectory(this, "랜덤 감상할 폴더를 선택하세요") is { } path)
            RequestFolder(WindowsPath.Normalize(path));
    }

    internal bool RequestFolder(WindowsPath folder, Guid? categoryId = null, bool direct = false,
        MediaType? preferredType = null)
    {
        if (!CanStartFolder) return false;
        if (!direct && (!IsVisible || WindowState == WindowState.Minimized)) Lifecycle?.Restore();
        RunFolderTask(async () =>
        {
            var matches = await Task.Run(() => database.GetFolderCategories(folder));
            if (!CanFinishFolderRequest(direct)) return;
            if (matches.Count == 0)
            {
                if (direct) ShowManager();
                BeginFolderSetup(folder, preferredType: preferredType);
                return;
            }
            var ids = matches.Where(c => categoryId is null || c.Id == categoryId).Select(c => c.Id).ToArray();
            if (ids.Length == 0)
            {
                ShowLifecycleError("현재 분류에서 이 폴더를 사용할 수 없습니다. 분류 관리에서 소스 폴더와 활성 상태를 확인하세요.");
                return;
            }
            StartFolderViewing(folder, ids, direct);
        });
        return true;
    }

    private bool CanFinishFolderRequest(bool direct = false)
    {
        if (!Blocked && (direct || (LibraryPane.IsVisible && WindowState != WindowState.Minimized))) return true;
        if (!exitRequested && !Scans.IsClosing) ShowLifecycleError("폴더 요청이 취소되었습니다. 다시 시도하세요.");
        return false;
    }

    private async void StartFolderViewing(WindowsPath folder, Guid[] ids, bool direct = false)
        => await StartViewingAsync(null, ids, folder, direct);

    private void ShowTools(object sender, RoutedEventArgs e)
    {
        FolderCommand.IsEnabled = CanStartFolder;
        Tools.ContextMenu.PlacementTarget = Tools;
        Tools.ContextMenu.IsOpen = true;
    }

    private void ShowExplorerOptions(object sender, RoutedEventArgs e)
    {
        if (Blocked) return;
        try
        {
            var state = ExplorerMenu.GetState();
            if (state == ExplorerMenu.State.Conflict)
            {
                ShowLifecycleError("같은 이름의 다른 탐색기 명령이 있습니다. 기존 설정을 그대로 두었습니다.");
                return;
            }
            bool installed = state == ExplorerMenu.State.Installed;
            bool repair = state == ExplorerMenu.State.NeedsRepair;
            string message = installed
                ? "현재 계정의 폴더와 미디어 파일 우클릭 메뉴에서 Random Multimedia Manager를 제거할까요?"
                : repair ? "이전 경로 또는 일부 설정이 남아 있습니다. 폴더와 미디어 파일 메뉴를 현재 앱으로 다시 연결할까요?\n\n예 — 다시 연결\n아니요 — 메뉴 제거\n취소 — 유지"
                : "현재 계정의 탐색기 우클릭 메뉴에 다음 명령을 추가할까요?\n\n폴더와 빈 공간  ·  랜덤 감상, 폴더 추가\n만화 압축 파일과 영상  ·  감상, 폴더 랜덤 감상, 목록에서 보기, 폴더 추가, 즐겨찾기, 기간·영구 제외\n\n앱을 옮기기 전에 이 메뉴에서 해제하세요. Windows 11에서는 ‘더 많은 옵션 표시’에 나타날 수 있습니다.";
            var answer = MessageBox.Show(this, message, "탐색기 우클릭 메뉴",
                repair ? MessageBoxButton.YesNoCancel : MessageBoxButton.YesNo, MessageBoxImage.Question,
                repair ? MessageBoxResult.Cancel : MessageBoxResult.No);
            if (Blocked || (answer != MessageBoxResult.Yes && !(repair && answer == MessageBoxResult.No))) return;
            if (installed || answer == MessageBoxResult.No)
            {
                ExplorerMenu.Remove();
                ShowLifecycleError("탐색기 우클릭 메뉴를 제거했습니다.");
            }
            else
            {
                ExplorerMenu.Install();
                ShowLifecycleError("탐색기 우클릭 메뉴를 연결했습니다. Windows 11에서는 ‘더 많은 옵션 표시’도 확인하세요.");
            }
        }
        catch (Exception ex) { ShowLifecycleError("탐색기 메뉴를 변경하지 못했습니다. " + ex.Message); }
    }
}
