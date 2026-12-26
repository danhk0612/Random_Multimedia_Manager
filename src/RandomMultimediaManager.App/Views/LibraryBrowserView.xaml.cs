using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Threading;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.App.Sessions;

namespace RandomMultimediaManager.App.Views;

public partial class LibraryBrowserView : UserControl
{
    private readonly Action<ProcessStartInfo> startExplorer;
    private bool initializing;
    private Task loading = Task.CompletedTask;
    private long explorerRequest;
    private bool explorerBusy;
    private bool savingFlag;
    private bool playerOpen;
    private bool periodWasActive;
    private bool refreshingExpiry;
    private readonly DispatcherTimer expiryTimer = new(DispatcherPriority.Background);
    public ScanCoordinator? Scans { get; set; }
    public ViewingAccess? Access { get; set; }

    public LibraryBrowserView() : this(start => Process.Start(start)) { }

    public LibraryBrowserView(Action<ProcessStartInfo> startExplorer)
    {
        this.startExplorer = startExplorer;
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is LibraryBrowserViewModel previous)
                previous.VisibleItems.CollectionChanged -= RowsChanged;
            if (e.NewValue is LibraryBrowserViewModel current)
                current.VisibleItems.CollectionChanged += RowsChanged;
        };
        expiryTimer.Tick += RefreshExpired;
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) FileMenu.IsOpen = false;
            ScheduleExpiry();
        };
    }

    public event Action<Guid>? ManualOpenRequested;
    public event Action? AddFolderRequested;
    public event Action<string>? FolderRandomRequested;
    public Task RefreshAsync() => DataContext is LibraryBrowserViewModel viewModel
        ? viewModel.RefreshAsync() : Task.CompletedTask;

    private void BrowserSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged) return;
        bool compact = e.NewSize.Height < 390;
        if (e.PreviousSize.Height > 0 && compact == (e.PreviousSize.Height < 390)) return;
        Body.Margin = new Thickness(16, compact ? 6 : 12, 16, compact ? 6 : 12);
        FilterBar.Margin = new Thickness(0, compact ? 6 : 12, 0, compact ? 6 : 12);
        TableHeader.Height = compact ? 28 : 34;
        Details.Margin = new Thickness(0, compact ? 6 : 10, 0, 0);
        FileMetadata.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        CompactProgress.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        FileList.Resources["FileRowHeight"] = compact ? 29d : 34d;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        AddFirstFolder.Visibility = AddFolderRequested is null ? Visibility.Collapsed : Visibility.Visible;
        if (DataContext is not LibraryBrowserViewModel model) return;
        UpdateSortMarks(model);
        ScheduleExpiry();
        // WPF can reattach this view while a viewer is open. Replacing Categories
        // would reset both the current category and the independent random checks.
        if (model.Categories.Count == 0) await ReloadAsync();
        else if (!initializing) await model.RefreshAsync();
    }

    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleExpiry();
        if (e.Action is not (NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Move)) return;
        // Selection can survive a reset while its recycled row has moved out of the viewport.
        Dispatcher.InvokeAsync(() =>
        {
            if (IsVisible && FileList.SelectedItem is { } row) FileList.ScrollIntoView(row);
        }, DispatcherPriority.Loaded);
    }

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryBrowserViewModel model || sender is not Button header) return;
        var column = header == SortFavorite ? LibrarySort.Favorite : header == SortRecent ? LibrarySort.Recent :
            header == SortExcluded ? LibrarySort.Excluded : LibrarySort.Name;
        model.SortBy(column);
        UpdateSortMarks(model);
        if (model.SelectedItem is null && FileList.Items.Count > 0) FileList.ScrollIntoView(FileList.Items[0]);
    }

    private void UpdateSortMarks(LibraryBrowserViewModel model)
    {
        void Mark(Button button, TextBlock mark, LibrarySort column, string label)
        {
            bool current = model.SortColumn == column;
            mark.Text = !current ? "" : model.SortDescending ? " ↓" : " ↑";
            System.Windows.Automation.AutomationProperties.SetName(button,
                label + (!current ? " 정렬" : model.SortDescending ? " 내림차순" : " 오름차순"));
        }
        Mark(SortName, NameSortMark, LibrarySort.Name, "파일명");
        Mark(SortFavorite, FavoriteSortMark, LibrarySort.Favorite, "즐겨찾기");
        Mark(SortRecent, RecentSortMark, LibrarySort.Recent, "최근 감상");
        Mark(SortExcluded, ExcludedSortMark, LibrarySort.Excluded, "랜덤 제외");
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e) => AddFolderRequested?.Invoke();

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryBrowserViewModel viewModel) viewModel.ResetFilters();
    }

    private void BrowserKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || Keyboard.Modifiers != ModifierKeys.Control || !Search.IsVisible) return;
        e.Handled = true;
        Search.Focus();
        Search.SelectAll();
    }

    internal async Task ReloadAsync(Guid? preferredCategory = null)
    {
        if (initializing)
        {
            await loading;
            if (preferredCategory is null) return;
        }
        if (DataContext is not LibraryBrowserViewModel viewModel) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        loading = completion.Task;
        initializing = true;
        try
        {
            await viewModel.LoadCategoriesAsync();
            if (preferredCategory.HasValue && viewModel.Categories.FirstOrDefault(c => c.Id == preferredCategory) is { } category)
                viewModel.SelectedCategory = category;
            await viewModel.LoadSelectedCategoryAsync();
        }
        finally { initializing = false; completion.TrySetResult(); }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        expiryTimer.Stop();
        Interlocked.Increment(ref explorerRequest);
    }

    // Schedule only the earliest expiry, even when the active filter hides that row.
    private void ScheduleExpiry()
    {
        expiryTimer.Stop();
        if (refreshingExpiry || !IsLoaded || !IsVisible || Scans?.IsClosing == true ||
            DataContext is not LibraryBrowserViewModel { NextExclusionExpiryUtc: long until }) return;
        long delay = until - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        expiryTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(delay, 50, 60_000));
        expiryTimer.Start();
    }

    private async void RefreshExpired(object? sender, EventArgs e)
    {
        expiryTimer.Stop();
        if (!IsVisible || !IsLoaded || Scans?.IsClosing == true ||
            DataContext is not LibraryBrowserViewModel { NextExclusionExpiryUtc: long until } model) return;
        if (until > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) { ScheduleExpiry(); return; }
        FileMenu.IsOpen = false;
        refreshingExpiry = true;
        try { await model.RefreshAsync(); }
        finally { refreshingExpiry = false; ScheduleExpiry(); }
    }

    internal void SetPlayerOpen(bool open)
    {
        if (playerOpen == open) return;
        playerOpen = open;
        FileMenu.IsOpen = false;
        ManageFolders.IsEnabled = AddFirstFolder.IsEnabled = !open;
        CurrentRandom.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (DataContext is LibraryBrowserViewModel model) UpdateActions(model);
    }

    private async void CategorySelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (initializing || !IsLoaded || DataContext is not LibraryBrowserViewModel viewModel) return;
        await viewModel.LoadSelectedCategoryAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is LibraryBrowserViewModel viewModel) await viewModel.RefreshAsync();
    }

    private async void FileSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is not LibraryBrowserViewModel viewModel) return;
        FileMenu.IsOpen = false;
        UpdateActions(viewModel);
        var selected = viewModel.SelectedItem;
        await viewModel.LoadSelectedProgressAsync();
        // Showing file details can shrink the viewport below the row that was just selected.
        if (IsVisible && selected is not null && ReferenceEquals(selected, FileList.SelectedItem))
            FileList.ScrollIntoView(selected);
    }

    private void UpdateActions(LibraryBrowserViewModel viewModel)
    {
        ManualOpenButton.IsEnabled = !playerOpen && !savingFlag && viewModel.CanOpenSelected;
        MoreActions.IsEnabled = ExplorerButton.IsEnabled = !playerOpen && !savingFlag && !explorerBusy && viewModel.CanShowSelectedInExplorer;
    }

    // A menu is a separate popup. Never apply its command to a replacement row after a refresh/filter.
    private LibraryFileRow? CommandRow(object sender)
    {
        if (playerOpen || !IsVisible || !IsEnabled || savingFlag || Scans?.IsClosing == true ||
            DataContext is not LibraryBrowserViewModel { CanOpenSelected: true, SelectedItem: { } row }) return null;
        return sender is MenuItem && !ReferenceEquals(FileMenu.Tag, row) ? null : row;
    }

    private void OpenManual_Click(object sender, RoutedEventArgs e)
    {
        if (CommandRow(sender) is { } selected) ManualOpenRequested?.Invoke(selected.Item.Id);
    }

    private void FileKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) OpenManual_Click(sender, e);
    }

    private bool SelectRowAt(object source)
    {
        if (source is not DependencyObject target ||
            ItemsControl.ContainerFromElement(FileList, target) is not ListBoxItem { Content: LibraryFileRow row })
            return false;
        FileList.SelectedItem = row;
        return true;
    }

    private void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !SelectRowAt(e.OriginalSource)) return;
        e.Handled = true;
        OpenManual_Click(sender, e);
    }

    private void FileContextOpening(object sender, ContextMenuEventArgs e)
    {
        bool keyboard = e.CursorLeft == -1 && e.CursorTop == -1;
        if ((!keyboard && !SelectRowAt(e.OriginalSource)) || !PrepareFileMenu()) e.Handled = true;
    }

    private bool PrepareFileMenu()
    {
        if (explorerBusy || CommandRow(FileList) is not { } row) return false;
        FileMenu.Tag = row;
        ContextFolder.Visibility = FolderRandomRequested is null ? Visibility.Collapsed : Visibility.Visible;
        // The in-session picker has no scan coordinator and must not change the active visit's flags.
        FlagSeparator.Visibility = ContextFavorite.Visibility = ContextExcluded.Visibility = ContextPeriod.Visibility =
            Scans is null ? Visibility.Collapsed : Visibility.Visible;
        ContextFavorite.Header = row.Item.IsFavorite ? "즐겨찾기 해제" : "즐겨찾기 추가";
        ContextExcluded.Header = row.Item.IsRandomExcluded ? "영구 랜덤 제외 해제" : "영구 랜덤 제외";
        int days = ((LibraryBrowserViewModel)DataContext).ExclusionDays;
        periodWasActive = row.TemporarilyExcluded;
        ContextPeriod.IsEnabled = periodWasActive || days > 0;
        ContextPeriod.Header = periodWasActive && row.ExcludedUntilUtc is long end
            ? $"기간 제외 해제 ({DateTimeOffset.FromUnixTimeMilliseconds(end).ToLocalTime():MM-dd HH:mm}까지)"
            : days == 0 ? "기간 제외 꺼짐 · 감상 설정에서 변경" : $"{days}일간 랜덤 제외";
        return true;
    }

    private void MoreActions_Click(object sender, RoutedEventArgs e)
    {
        if (!PrepareFileMenu()) return;
        FileMenu.PlacementTarget = MoreActions;
        FileMenu.Placement = PlacementMode.Bottom;
        FileMenu.IsOpen = true;
    }

    private void FileMenuClosed(object sender, RoutedEventArgs e)
    {
        FileMenu.ClearValue(ContextMenu.PlacementTargetProperty);
        FileMenu.ClearValue(ContextMenu.PlacementProperty);
    }

    private void FolderRandom_Click(object sender, RoutedEventArgs e)
    {
        if (CommandRow(sender) is { } row && Path.GetDirectoryName(row.Item.Path) is { Length: > 0 } folder)
            FolderRandomRequested?.Invoke(folder);
    }

    private async void Flag_Click(object sender, RoutedEventArgs e)
    {
        if (Scans is not { } scans || DataContext is not LibraryBrowserViewModel viewModel ||
            CommandRow(sender) is not { } row) return;
        savingFlag = true;
        UpdateActions(viewModel);
        try
        {
            await viewModel.TrackOperation(SaveFlagAsync());
        }
        catch (Exception ex)
        {
            if (IsVisible && !scans.IsClosing) viewModel.ReportMessage($"설정을 저장하지 못했습니다. {ex.Message}");
        }
        finally
        {
            savingFlag = false;
            UpdateActions(viewModel);
        }

        async Task SaveFlagAsync()
        {
            if (!scans.Completion.IsCompleted)
            {
                viewModel.ReportMessage("스캔이 끝난 뒤 다시 시도하세요.");
                return;
            }
            using var admission = await scans.EnterExclusiveAsync();
            if (scans.IsClosing || !IsVisible || !ReferenceEquals(viewModel.SelectedItem, row)) return;
            if (admission is null)
            {
                viewModel.ReportMessage("다른 작업이 끝난 뒤 다시 시도하세요.");
                return;
            }
            if (sender == ContextPeriod)
            {
                // An expired menu must not turn an intended release into a fresh exclusion.
                if (periodWasActive != row.TemporarilyExcluded) await viewModel.RefreshAsync();
                else await viewModel.ToggleTemporaryAsync(row);
            }
            else await viewModel.ToggleFlagAsync(row, favorite: sender == ContextFavorite);
        }
    }

    private async void ShowInExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not LibraryBrowserViewModel viewModel || CommandRow(sender) is not { } selected || explorerBusy) return;
        Task operation = ShowInExplorerAsync(viewModel, selected, Interlocked.Increment(ref explorerRequest));
        await viewModel.TrackOperation(operation);
    }

    private async Task ShowInExplorerAsync(LibraryBrowserViewModel viewModel,
        LibraryFileRow selected, long request)
    {
        IDisposable? admission = null;
        explorerBusy = true;
        UpdateActions(viewModel);
        try
        {
            if (Scans is not null)
            {
                admission = await Scans.EnterExclusiveAsync();
                if (admission is null) throw new OperationCanceledException("종료 중이거나 다른 작업에서 접근 중입니다.");
            }
            var access = Access
                ?? throw new InvalidOperationException("연결 확인과 IO admission을 사용할 수 없습니다.");
            if (!IsCurrentRequest(request, viewModel, selected)) return;
            if (!await viewModel.IsCurrentItemExplorerEligibleAsync(selected))
                throw new IOException("파일이 삭제 격리 중이거나 DB 목록에서 변경되어 위치 열기를 취소했습니다.");

            // CheckAsync observes the binding and probes file access off the UI thread.
            var ticket = await Task.Run(() => access.CheckAsync(selected.Item.Path, CancellationToken.None));
            bool currentTicket = await Task.Run(() => access.RecheckAsync(selected.Item.Path, ticket, CancellationToken.None));
            bool eligible = await viewModel.IsCurrentItemExplorerEligibleAsync(selected);
            if (!currentTicket || !IsCurrentRequest(request, viewModel, selected) || !eligible)
                throw new IOException("연결 상태 또는 선택 항목이 바뀌어 위치 열기를 취소했습니다.");

            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add($"/select,{selected.Item.Path}");
            startExplorer(start);
            viewModel.ReportMessage("현재 연결 대상과 접근을 확인하고 탐색기에서 위치를 열었습니다.");
        }
        catch (OperationCanceledException ex)
        {
            if (IsCurrentRequest(request, viewModel, selected))
                viewModel.ReportMessage($"탐색기 위치 열기를 취소했습니다: {ex.Message}");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or ArgumentException
            or UnauthorizedAccessException or NotSupportedException)
        {
            if (IsCurrentRequest(request, viewModel, selected))
                viewModel.ReportMessage($"탐색기에서 위치를 열지 못했습니다: {ex.Message}");
        }
        catch (IOException ex)
        {
            if (IsCurrentRequest(request, viewModel, selected)) viewModel.ReportMessage(ex.Message);
        }
        finally
        {
            admission?.Dispose();
            explorerBusy = false;
            if (IsLoaded && DataContext == viewModel)
                UpdateActions(viewModel);
        }
    }

    private bool IsCurrentRequest(long request, LibraryBrowserViewModel viewModel, LibraryFileRow selected) =>
        request == Volatile.Read(ref explorerRequest) && IsLoaded && IsVisible && DataContext == viewModel
        && ReferenceEquals(viewModel.SelectedItem, selected)
        && Scans?.IsClosing != true;
}
