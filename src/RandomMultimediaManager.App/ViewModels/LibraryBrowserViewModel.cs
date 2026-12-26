using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.ViewModels;

internal enum LibrarySort { Name, Favorite, Recent, Excluded }

public sealed record LibraryBooleanFilter(string Label, bool? Value);

public sealed record LibraryFileRow(MediaItem Item, string CategoryName, long? LastViewedAtUtc)
{
    public string FileName => Path.GetFileName(Item.Path);
    public string TypeLabel => Item.MediaType == MediaType.Comic ? "만화" : "영상";
    public string AvailabilityLabel => Item.IsMissing ? "누락" : "등록됨";
    public string FavoriteLabel => Item.IsFavorite ? "즐겨찾기" : "일반";
    public long? ExcludedUntilUtc { get; init; }
    public bool TemporarilyExcluded => ExcludedUntilUtc > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public string ExclusionLabel => Item.IsRandomExcluded ? "랜덤 제외" : TemporarilyExcluded ? "기간 제외" : "랜덤 포함";
    internal bool IsExcludedAt(long nowUtc) => Item.IsRandomExcluded || ExcludedUntilUtc > nowUtc;
    public string SizeLabel => FormatSize(Item.FileSize);
    public string LastWriteLabel => FormatLocalTime(Item.LastWriteTimeUtc);
    public string LastViewedLabel => LastViewedAtUtc is { } value
        ? DateTimeOffset.FromUnixTimeMilliseconds(value).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)
        : "감상 기록 없음";
    public bool CanOpen => !Item.IsMissing;

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = Math.Max(0, bytes);
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{size:0} {units[unit]}" : $"{size:0.##} {units[unit]}";
    }

    private static string FormatLocalTime(long fileTimeUtc)
    {
        try { return DateTimeOffset.FromUnixTimeMilliseconds(fileTimeUtc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture); }
        catch (ArgumentOutOfRangeException) { return "알 수 없음"; }
    }
}

public sealed class LibraryBrowserViewModel : INotifyPropertyChanged
{
    private static readonly LibraryBooleanFilter[] favoriteFilters =
    [
        new("즐겨찾기 전체", null), new("즐겨찾기", true), new("즐겨찾기 아님", false)
    ];
    private static readonly LibraryBooleanFilter[] excludedFilters =
    [
        new("랜덤 전체", null), new("랜덤 제외", true), new("랜덤 포함", false)
    ];
    private static readonly LibraryBooleanFilter[] historyFilters =
    [
        new("감상 전체", null), new("감상 기록 있음", true), new("감상 기록 없음", false)
    ];

    // One Reset for a new projection. Single-file updates still use the ordinary item notifications.
    private sealed class FileRows : ObservableCollection<LibraryFileRow>
    {
        public void ReplaceAll(IEnumerable<LibraryFileRow> rows)
        {
            CheckReentrancy();
            Items.Clear();
            foreach (var row in rows) Items.Add(row);
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    private readonly LibraryDatabase database;
    private readonly FileRows visibleRows = [];
    private List<LibraryFileRow> categoryItems = [];
    private readonly object readGate = new();
    private readonly HashSet<Task> pendingReads = [];
    private Category? selectedCategory;
    private LibraryFileRow? selectedItem;
    private string selectedProgressText = "파일을 선택하세요.";
    private int progressVersion;
    private string searchText = string.Empty;
    private LibraryBooleanFilter selectedFavoriteFilter = favoriteFilters[0];
    private LibraryBooleanFilter selectedExcludedFilter = excludedFilters[0];
    private LibraryBooleanFilter selectedHistoryFilter = historyFilters[0];
    private string statusMessage = "분류를 선택하세요.";
    private int loadVersion;
    private int publishedLoadVersion;
    private volatile bool exitRequested;

    public LibraryBrowserViewModel(LibraryDatabase database) => this.database = database;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<Category> Categories { get; } = [];
    public ObservableCollection<LibraryFileRow> VisibleItems => visibleRows;
    public IReadOnlyList<LibraryBooleanFilter> FavoriteFilters => favoriteFilters;
    public IReadOnlyList<LibraryBooleanFilter> ExcludedFilters => excludedFilters;
    public IReadOnlyList<LibraryBooleanFilter> HistoryFilters => historyFilters;

    internal LibrarySort SortColumn { get; private set; } = LibrarySort.Name;
    internal bool SortDescending { get; private set; }
    internal int ExclusionDays { get; private set; }
    internal long? NextExclusionExpiryUtc { get; private set; }

    internal void SortBy(LibrarySort column)
    {
        if (exitRequested) return;
        SortDescending = column == SortColumn ? !SortDescending : column != LibrarySort.Name;
        SortColumn = column;
        OnPropertyChanged(nameof(SortColumn));
        OnPropertyChanged(nameof(SortDescending));
        if (categoryItems.Count < 2) return;
        long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        SortRows(categoryItems, SortColumn, SortDescending, nowUtc);
        ApplyFilters(asOf: nowUtc);
    }

    // Use one instant for the entire sort so expiration cannot change the comparison mid-sort.
    private static void SortRows(List<LibraryFileRow> rows, LibrarySort column, bool descending, long nowUtc)
    {
        if (rows.Count < 2) return;
        int Compare(LibraryFileRow a, LibraryFileRow b) => CompareRows(a, b, column, descending, nowUtc);

        // Scans often yield a single directory in name order. Verify actual order including path ties.
        bool reverse = Compare(rows[0], rows[^1]) > 0;
        for (int i = 1; i < rows.Count; i++)
        {
            int order = Compare(rows[i - 1], rows[i]);
            if (reverse ? order >= 0 : order <= 0) continue;
            // In a mixed tree, extract each file name once instead of re-reading paths for every comparison.
            var keys = rows.Select(row => (Row: row, row.FileName)).ToArray();
            Array.Sort(keys, (a, b) => CompareRows(a.Row, b.Row, column, descending, nowUtc, a.FileName, b.FileName));
            for (int j = 0; j < keys.Length; j++) rows[j] = keys[j].Row;
            return;
        }
        if (reverse) rows.Reverse();
    }

    private static int CompareRows(LibraryFileRow left, LibraryFileRow right, LibrarySort column, bool descending,
        long nowUtc, string? leftName = null, string? rightName = null)
    {
        // A file with no history always follows the dated entries, even in oldest-first order.
        if (column == LibrarySort.Recent && left.LastViewedAtUtc.HasValue != right.LastViewedAtUtc.HasValue)
            return left.LastViewedAtUtc.HasValue ? -1 : 1;

        int result = column switch
        {
            LibrarySort.Favorite => left.Item.IsFavorite.CompareTo(right.Item.IsFavorite),
            LibrarySort.Recent => Nullable.Compare(left.LastViewedAtUtc, right.LastViewedAtUtc),
            LibrarySort.Excluded => left.IsExcludedAt(nowUtc).CompareTo(right.IsExcludedAt(nowUtc)),
            _ => 0
        };
        if (result != 0) return descending ? -result : result;

        result = leftName is not null
            ? StringComparer.OrdinalIgnoreCase.Compare(leftName, rightName)
            : Path.GetFileName(left.Item.Path.AsSpan()).CompareTo(
                Path.GetFileName(right.Item.Path.AsSpan()), StringComparison.OrdinalIgnoreCase);
        if (result != 0) return column == LibrarySort.Name && descending ? -result : result;
        return StringComparer.OrdinalIgnoreCase.Compare(left.Item.Path, right.Item.Path);
    }

    public Category? SelectedCategory
    {
        get => selectedCategory;
        set
        {
            if (selectedCategory?.Id == value?.Id) return;
            selectedCategory = value;
            ExclusionDays = 0;
            NextExclusionExpiryUtc = null;
            categoryItems.Clear();
            VisibleItems.Clear();
            SelectedItem = null;
            OnPropertyChanged();
        }
    }

    public LibraryFileRow? SelectedItem
    {
        get => selectedItem;
        set
        {
            if (ReferenceEquals(selectedItem, value)) return;
            selectedItem = value;
            Interlocked.Increment(ref progressVersion);
            SelectedProgressText = value is null ? "파일을 선택하세요." : "불러오는 중입니다.";
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasSelectedItem));
            OnPropertyChanged(nameof(CanOpenSelected));
            OnPropertyChanged(nameof(CanShowSelectedInExplorer));
        }
    }

    public bool HasSelectedItem => SelectedItem is not null;
    public bool CanOpenSelected => SelectedItem?.CanOpen == true && !exitRequested;
    public bool CanShowSelectedInExplorer => SelectedItem is { Item.IsMissing: false } && !exitRequested;
    public string SelectedProgressText { get => selectedProgressText; private set => Set(ref selectedProgressText, value); }

    public string SearchText
    {
        get => searchText;
        set
        {
            if (!Set(ref searchText, value)) return;
            ApplyFilters();
        }
    }

    public LibraryBooleanFilter SelectedFavoriteFilter
    {
        get => selectedFavoriteFilter;
        set { if (Set(ref selectedFavoriteFilter, value)) ApplyFilters(); }
    }

    public LibraryBooleanFilter SelectedExcludedFilter
    {
        get => selectedExcludedFilter;
        set { if (Set(ref selectedExcludedFilter, value)) ApplyFilters(); }
    }

    public LibraryBooleanFilter SelectedHistoryFilter
    {
        get => selectedHistoryFilter;
        set { if (Set(ref selectedHistoryFilter, value)) ApplyFilters(); }
    }

    public string StatusMessage { get => statusMessage; private set => Set(ref statusMessage, value); }

    public bool HasFilters => SearchText.Length > 0 || SelectedFavoriteFilter.Value.HasValue ||
        SelectedHistoryFilter.Value.HasValue || SelectedExcludedFilter.Value.HasValue;

    internal void ResetFilters()
    {
        if (!HasFilters) return;
        Set(ref searchText, string.Empty, nameof(SearchText));
        Set(ref selectedFavoriteFilter, favoriteFilters[0], nameof(SelectedFavoriteFilter));
        Set(ref selectedHistoryFilter, historyFilters[0], nameof(SelectedHistoryFilter));
        Set(ref selectedExcludedFilter, excludedFilters[0], nameof(SelectedExcludedFilter));
        ApplyFilters();
    }

    public Task LoadCategoriesAsync() => exitRequested
        ? Task.CompletedTask : TrackRead(LoadCategoriesCoreAsync());

    private async Task LoadCategoriesCoreAsync()
    {
        try
        {
            var categories = await Task.Run(database.GetCategories);
            if (exitRequested) return;
            Categories.Clear();
            foreach (var category in categories) Categories.Add(category);
            SelectedCategory = Categories.FirstOrDefault();
        }
        catch (Exception ex)
        {
            if (!exitRequested) StatusMessage = $"분류 목록을 불러오지 못했습니다: {ex.Message}";
        }
    }

    public Task LoadSelectedCategoryAsync() => exitRequested
        ? Task.CompletedTask : TrackRead(LoadSelectedCategoryCoreAsync());

    private async Task LoadSelectedCategoryCoreAsync()
    {
        Category? category = SelectedCategory;
        int requestVersion = Interlocked.Increment(ref loadVersion);
        if (category is null)
        {
            NextExclusionExpiryUtc = null;
            categoryItems.Clear();
            VisibleItems.Clear();
            SelectedItem = null;
            StatusMessage = Categories.Count == 0 ? "등록된 분류가 없습니다." : "분류를 선택하세요.";
            return;
        }

        StatusMessage = "파일 목록을 불러오는 중입니다.";
        try
        {
            var column = SortColumn;
            bool descending = SortDescending;
            long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long? nextExpiry = null;
            var (rows, days) = await Task.Run(() =>
            {
                var result = database.GetLibraryRows(category.Id, (item, viewedAt, until) =>
                {
                    // Include filtered-out items: an expiry may make a hidden item visible.
                    if (until > nowUtc && (nextExpiry is null || until < nextExpiry)) nextExpiry = until;
                    return new LibraryFileRow(item, category.Name, viewedAt) { ExcludedUntilUtc = until };
                });
                SortRows(result.Rows, column, descending, nowUtc);
                return result;
            });
            if (exitRequested || requestVersion != loadVersion || category.Id != SelectedCategory?.Id) return;
            if (column != SortColumn || descending != SortDescending) SortRows(rows, SortColumn, SortDescending, nowUtc);
            categoryItems = rows;
            publishedLoadVersion = requestVersion;
            ExclusionDays = days;
            NextExclusionExpiryUtc = nextExpiry;
            ApplyFilters(reloaded: true, asOf: nowUtc);
        }
        catch (Exception ex)
        {
            if (exitRequested || requestVersion != loadVersion || category.Id != SelectedCategory?.Id) return;
            ExclusionDays = 0;
            NextExclusionExpiryUtc = null;
            categoryItems.Clear();
            VisibleItems.Clear();
            SelectedItem = null;
            StatusMessage = $"파일 목록을 불러오지 못했습니다: {ex.Message}";
        }
    }

    public Task RefreshAsync() => LoadSelectedCategoryAsync();

    public Task LoadSelectedProgressAsync() => exitRequested
        ? Task.CompletedTask : TrackRead(LoadSelectedProgressCoreAsync());

    private async Task LoadSelectedProgressCoreAsync()
    {
        LibraryFileRow? row = SelectedItem;
        int requestVersion = Interlocked.Increment(ref progressVersion);
        if (row is null)
        {
            SelectedProgressText = "파일을 선택하세요.";
            return;
        }

        try
        {
            StoredProgress? progress = await Task.Run(() => database.GetProgress(row.Item.Id));
            if (exitRequested || requestVersion != progressVersion || SelectedItem?.Item.Id != row.Item.Id) return;
            SelectedProgressText = progress is null ? "저장된 진행 없음" : FormatProgress(progress.Position);
        }
        catch (Exception ex)
        {
            if (!exitRequested && requestVersion == progressVersion && SelectedItem?.Item.Id == row.Item.Id)
                StatusMessage = $"진행 정보를 불러오지 못했습니다: {ex.Message}";
        }
    }

    public void ReportMessage(string message) => StatusMessage = message;

    private MediaItem CheckWritableItem(LibraryFileRow row)
    {
        var item = database.GetSessionItem(row.Item.Id);
        if (item.IsMissing || item.Path != row.Item.Path || item.CategoryId != row.Item.CategoryId ||
            database.GetDeletionIsolationSnapshot(includeCategories: true).IsCategoryBlocked(item.CategoryId))
            throw new InvalidOperationException("파일 상태가 변경되었습니다. 목록을 새로고침하세요.");
        return item;
    }

    internal async Task ToggleTemporaryAsync(LibraryFileRow row)
    {
        if (exitRequested || !row.CanOpen || !ReferenceEquals(SelectedItem, row)) return;
        long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        bool exclude = !(row.ExcludedUntilUtc > nowUtc);
        if (exclude && ExclusionDays == 0)
        {
            StatusMessage = "감상 설정에서 최근 감상 제외 기간을 1일 이상으로 지정하세요.";
            return;
        }

        var until = await Task.Run(() => database.SetTemporaryExclusion(CheckWritableItem(row).Id, exclude, nowUtc));
        if (exitRequested || SelectedCategory?.Id != row.Item.CategoryId) return;
        var refresh = RefreshAsync();
        int version = loadVersion;
        await refresh;
        if (exitRequested || version != loadVersion || version != publishedLoadVersion ||
            SelectedCategory?.Id != row.Item.CategoryId) return;

        if (until is long expires)
        {
            var localTime = DateTimeOffset.FromUnixTimeMilliseconds(expires).ToLocalTime();
            int days = TimeSpan.FromMilliseconds(expires - nowUtc).Days;
            StatusMessage = $"{days}일간 랜덤 감상에서 제외했습니다. {localTime:yyyy-MM-dd HH:mm:ss}까지입니다.";
        }
        else StatusMessage = "기간 제외를 해제했습니다.";
    }

    internal async Task ToggleFlagAsync(LibraryFileRow row, bool favorite)
    {
        if (exitRequested || !row.CanOpen || !ReferenceEquals(SelectedItem, row)) return;
        int version = loadVersion;
        // A refresh may already have read the old flags and still be sorting in the background.
        bool refreshing = version != publishedLoadVersion;
        var updated = await Task.Run(() =>
        {
            var item = CheckWritableItem(row);
            if (favorite) database.SetFavorite(item.Id, !row.Item.IsFavorite);
            else database.SetRandomExcluded(item.Id, !row.Item.IsRandomExcluded);
            return row with { Item = database.GetSessionItem(item.Id) };
        });

        if (exitRequested || SelectedCategory?.Id != row.Item.CategoryId) return;
        if (refreshing || version != loadVersion || NextExclusionExpiryUtc <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
        {
            await RefreshAsync();
            return;
        }

        // Keep the pre-sorted category and the filtered projection in sync without rebuilding either.
        int index = categoryItems.IndexOf(row);
        if (index < 0) return;
        long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        PutSorted(categoryItems, index, updated, nowUtc);
        int visible = VisibleItems.IndexOf(row);
        bool selected = ReferenceEquals(SelectedItem, row);
        if (MatchesFilters(updated, nowUtc))
        {
            PutSorted(VisibleItems, visible, updated, nowUtc);
            if (selected) SelectedItem = updated;
        }
        else if (visible >= 0)
        {
            VisibleItems.RemoveAt(visible);
            if (selected) SelectedItem = null;
        }
        StatusMessage = VisibleItems.Count == 0 ? NoMatches : string.Empty;
    }

    private void PutSorted(IList<LibraryFileRow> rows, int index, LibraryFileRow updated, long nowUtc)
    {
        int Compare(LibraryFileRow row) => CompareRows(row, updated, SortColumn, SortDescending, nowUtc);
        if (index >= 0)
        {
            if (Compare(rows[index]) == 0)
            {
                rows[index] = updated;
                return;
            }
            rows.RemoveAt(index);
        }

        int start = 0, end = rows.Count;
        while (start < end)
        {
            int middle = start + (end - start) / 2;
            if (Compare(rows[middle]) < 0) start = middle + 1;
            else end = middle;
        }
        rows.Insert(start, updated);
    }

    public Task<bool> IsCurrentItemExplorerEligibleAsync(LibraryFileRow row) => Task.Run(() =>
        !exitRequested && !row.Item.IsMissing && !database.IsDisposed
        && !database.IsDeletionBlocked(row.Item.PathKey)
        && !database.GetDeletionIsolationSnapshot(includeCategories: true).IsCategoryBlocked(row.Item.CategoryId)
        && database.GetItems(row.Item.CategoryId).Any(item => item.Id == row.Item.Id
            && item.Path == row.Item.Path && !item.IsMissing));

    public Task TrackOperation(Task operation) => TrackRead(operation);

    public void SetExitRequested(bool value)
    {
        exitRequested = value;
        if (value)
        {
            Interlocked.Increment(ref loadVersion);
            Interlocked.Increment(ref progressVersion);
        }
        else if (SelectedItem is not null)
            _ = LoadSelectedProgressAsync();
    }

    public async Task WaitForPendingReadsAsync()
    {
        while (true)
        {
            Task[] reads;
            lock (readGate) reads = pendingReads.ToArray();
            if (reads.Length == 0) return;
            try { await Task.WhenAll(reads); }
            catch { /* The UI operation reports its own read failure; exit still waits for completion. */ }
        }
    }

    private Task TrackRead(Task operation)
    {
        lock (readGate) pendingReads.Add(operation);
        _ = operation.ContinueWith(_ =>
        {
            lock (readGate) pendingReads.Remove(operation);
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return operation;
    }

    private const string NoMatches = "검색 결과가 없습니다. 검색어나 필터를 바꾸거나 초기화하세요.";

    private bool MatchesFilters(LibraryFileRow row, long nowUtc)
    {
        if (SelectedFavoriteFilter.Value is { } favorite && row.Item.IsFavorite != favorite) return false;
        if (SelectedExcludedFilter.Value is { } excluded && row.IsExcludedAt(nowUtc) != excluded) return false;
        if (SelectedHistoryFilter.Value is { } viewed && row.LastViewedAtUtc.HasValue != viewed) return false;
        var term = SearchText.AsSpan().Trim();
        return term.IsEmpty || Path.GetFileName(row.Item.Path.AsSpan()).Contains(term, StringComparison.OrdinalIgnoreCase);
    }

    private void ApplyFilters(bool reloaded = false, long? asOf = null)
    {
        OnPropertyChanged(nameof(HasFilters));
        Guid? preserveId = SelectedItem?.Item.Id;
        // A DB refresh creates new records. WPF may retain an equal old instance after Reset,
        // skipping SelectionChanged and leaving progress stale even if the position changed.
        if (reloaded && preserveId.HasValue) SelectedItem = null;
        long nowUtc = asOf ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        visibleRows.ReplaceAll(HasFilters ? categoryItems.Where(row => MatchesFilters(row, nowUtc)) : categoryItems);
        SelectedItem = preserveId is { } id ? VisibleItems.FirstOrDefault(row => row.Item.Id == id) : null;
        StatusMessage = categoryItems.Count == 0
            ? (SelectedCategory is null ? "분류를 선택하세요." : "선택한 분류에 등록된 파일이 없습니다.")
            : VisibleItems.Count == 0 ? NoMatches : string.Empty;
    }

    private static string FormatProgress(PlaybackProgress position) => position.MediaType switch
    {
        MediaType.Comic when position.ComicPageIndex is { } page => position.ComicPageOffset is > 0 and <= 1
            ? $"페이지 {page + 1} · 세로 위치 {position.ComicPageOffset:P0}"
            : $"페이지 {page + 1}",
        MediaType.Video when position.VideoPositionMs is { } milliseconds =>
            TimeSpan.FromMilliseconds(milliseconds).ToString(@"hh\:mm\:ss", CultureInfo.CurrentCulture),
        _ => "저장된 진행 없음"
    };

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
