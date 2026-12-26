using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.Core;

internal static class T17Verification
{
    public static async Task RunAsync()
    {
        string root = Path.Combine(Path.GetTempPath(), "rmm-t17-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            using var database = LibraryDatabase.Open(Path.Combine(root, "library.db"));
            var category = new Category(Guid.NewGuid(), "Library", MediaType.Video);
            var otherCategory = new Category(Guid.NewGuid(), "Other", MediaType.Comic);
            database.SaveCategory(category);
            database.SaveCategory(otherCategory);

            MediaItem Add(string name, Category owner, bool favorite = false, bool excluded = false, bool missing = false)
            {
                string path = Path.Combine(root, name);
                File.WriteAllBytes(path, [1, 2, 3]);
                var file = new FileInfo(path);
                var item = new MediaItem(Guid.NewGuid(), owner.Id, owner.MediaType,
                    file.FullName, file.FullName.ToUpperInvariant(), file.Length, file.LastWriteTimeUtc.Ticks,
                    favorite, excluded);
                database.ApplyObservedItems([item], []);
                if (favorite) database.SetFavorite(item.Id, true);
                if (excluded) database.SetRandomExcluded(item.Id, true);
                if (missing) database.ApplyObservedItems([], [item.Id]);
                return item;
            }

            var alpha = Add("alpha.mp4", category, favorite: true);
            var beta = Add("beta.mp4", category, excluded: true);
            var gamma = Add("gamma.mp4", category, missing: true);
            var other = Add("other.cbz", otherCategory);
            database.CommitVisit(new(Guid.NewGuid(), alpha.Id, 1000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(50)));
            database.CommitVisit(new(Guid.NewGuid(), gamma.Id, 2000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(70)));
            database.SaveProgress(alpha.Id, PlaybackProgress.Video(65_000), 3000);

            var browser = new LibraryBrowserViewModel(database);
            await browser.LoadCategoriesAsync();
            browser.SelectedCategory = category;
            await browser.LoadSelectedCategoryAsync();
            Check(browser.VisibleItems.Count == 3, "T17 lists only files from the selected category");
            Check(browser.VisibleItems[0].FileName == "alpha.mp4"
                && browser.VisibleItems[0].CategoryName == category.Name
                && browser.VisibleItems[0].SizeLabel == "3 B"
                && browser.VisibleItems[0].LastViewedAtUtc == 1000,
                "T17 file information includes name, category, indexed size and last visit");
            browser.SelectedItem = browser.VisibleItems.Single(row => row.Item.Id == alpha.Id);
            await browser.LoadSelectedProgressAsync();
            Check(browser.SelectedProgressText == "00:01:05", "T17 file information includes stored playback progress");
            Check(browser.VisibleItems.Single(row => row.Item.Id == gamma.Id).CanOpen == false,
                "T17 missing files remain visible but cannot be manually opened");

            browser.SearchText = "ALPHA";
            Check(browser.VisibleItems.Count == 1 && browser.VisibleItems[0].Item.Id == alpha.Id,
                "T17 filename search ignores case");
            browser.SearchText = string.Empty;
            browser.SelectedFavoriteFilter = browser.FavoriteFilters.Single(filter => filter.Value == true);
            Check(browser.VisibleItems.Select(row => row.Item.Id).SequenceEqual([alpha.Id]),
                "T17 favorite filter");
            browser.SelectedFavoriteFilter = browser.FavoriteFilters[0];
            browser.SelectedExcludedFilter = browser.ExcludedFilters.Single(filter => filter.Value == true);
            Check(browser.VisibleItems.Select(row => row.Item.Id).SequenceEqual([beta.Id]),
                "T17 random exclusion filter");
            browser.SelectedExcludedFilter = browser.ExcludedFilters[0];
            browser.SelectedHistoryFilter = browser.HistoryFilters.Single(filter => filter.Value == true);
            Check(browser.VisibleItems.Select(row => row.Item.Id).SequenceEqual([alpha.Id, gamma.Id]),
                "T17 viewed history filter");
            browser.SelectedHistoryFilter = browser.HistoryFilters.Single(filter => filter.Value == false);
            Check(browser.VisibleItems.Select(row => row.Item.Id).SequenceEqual([beta.Id]),
                "T17 no-history filter");

            browser.SelectedHistoryFilter = browser.HistoryFilters[0];
            browser.SelectedItem = browser.VisibleItems.Single(row => row.Item.Id == alpha.Id);
            database.CommitVisit(new(Guid.NewGuid(), alpha.Id, 5000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(80)));
            database.CommitVisit(new(Guid.NewGuid(), alpha.Id, 4000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(90)));
            Directory.CreateDirectory(Path.Combine(root, "nested"));
            var nested = Add(Path.Combine("nested", "alpha.mp4"), category);
            await browser.RefreshAsync();
            var snapshot = database.GetSessionSnapshot();
            var scoped = database.GetSessionSnapshot(new HashSet<Guid> { category.Id });
            Check(scoped.Items.SequenceEqual(snapshot.Items.Where(item => item.CategoryId == category.Id)) &&
                scoped.LastViewed.OrderBy(x => x.Key).SequenceEqual(snapshot.LastViewed.OrderBy(x => x.Key)),
                "Library browser optimization preserves scoped random candidate ID order, flags and last visits");
            var expected = snapshot.Items.Where(item => item.CategoryId == category.Id)
                .Select(item => new LibraryFileRow(item, category.Name,
                    snapshot.LastViewed.TryGetValue(item.Id, out long time) ? time : null))
                .OrderBy(row => row.FileName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(row => row.Item.Path, StringComparer.OrdinalIgnoreCase);
            Check(browser.VisibleItems.SequenceEqual(expected),
                "P2 category rows match snapshot including tied file names, flags and null history");
            Check(browser.SelectedItem?.Item.Id == alpha.Id && browser.SelectedItem.LastViewedAtUtc == 5000,
                "P2 refresh retains selection and uses the latest visit regardless of insertion order");

            var tied = Add("Zulu.mp4", category);
            database.CommitVisit(new(Guid.NewGuid(), tied.Id, 5000, VisitOrigin.Manual,
                false, PlaybackProgress.Video(45)));
            await browser.RefreshAsync();
            bool Order(params MediaItem[] rows) => browser.VisibleItems.Select(row => row.Item.Id)
                .SequenceEqual(rows.Select(row => row.Id));
            Check(browser.SortColumn == LibrarySort.Name && !browser.SortDescending &&
                Order(alpha, nested, beta, gamma, tied), "Library default sorts by file name, then path");
            int resets = 0, individualChanges = 0;
            browser.VisibleItems.CollectionChanged += (_, change) =>
            {
                if (change.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset) resets++;
                else individualChanges++;
            };
            browser.SortBy(LibrarySort.Name);
            Check(resets == 1 && individualChanges == 0, "Library reorders a whole category in one notification");
            Check(browser.SortDescending && Order(tied, gamma, beta, alpha, nested),
                "Library descending file names keep path ties stable");

            var notifications = new List<string?>();
            browser.PropertyChanged += (_, change) => notifications.Add(change.PropertyName);
            browser.SortBy(LibrarySort.Recent);
            Check(browser.SortDescending && Order(alpha, tied, gamma, nested, beta) &&
                notifications.Contains(nameof(browser.SortColumn)) && notifications.Contains(nameof(browser.SortDescending)),
                "Library newest first, date ties by name, unseen last, both header properties notified");
            browser.SortBy(LibrarySort.Recent);
            Check(!browser.SortDescending && Order(gamma, alpha, tied, nested, beta) &&
                browser.SelectedItem?.Item.Id == alpha.Id, "Library oldest first still puts unseen last and keeps the selection");
            resets = individualChanges = 0;
            browser.SearchText = "  ALPHA  ";
            Check(resets == 1 && individualChanges == 0, "Library search sends one notification for all matches");
            Check(Order(alpha, nested), "Library search retains the recent order");
            browser.SelectedHistoryFilter = browser.HistoryFilters.Single(filter => filter.Value == true);
            Check(Order(alpha), "Library combines search and history while ordered");
            browser.ResetFilters();
            // Match the synchronous selection notification used by the WPF file browser.
            void ProgressOnSelection(object? sender, System.ComponentModel.PropertyChangedEventArgs change)
            {
                if (change.PropertyName == nameof(browser.SelectedItem) && browser.SelectedItem is not null)
                    _ = browser.LoadSelectedProgressAsync();
            }
            browser.PropertyChanged += ProgressOnSelection;
            database.SaveProgress(alpha.Id, PlaybackProgress.Video(123_000), 10_000);
            await browser.RefreshAsync();
            await browser.WaitForPendingReadsAsync();
            browser.PropertyChanged -= ProgressOnSelection;
            Check(ReferenceEquals(browser.SelectedItem, browser.VisibleItems.Single(row => row.Item.Id == alpha.Id)) &&
                browser.SelectedProgressText == "00:02:03", "Library refresh rebinds the selected row and reloads progress");
            Check(Order(gamma, alpha, tied, nested, beta) && browser.SelectedItem?.Item.Id == alpha.Id,
                "Library reset and refresh keep sort and selection");

            browser.SortBy(LibrarySort.Favorite);
            Check(browser.SortDescending && Order(alpha, nested, beta, gamma, tied), "Library favorites first");
            browser.SelectedItem = browser.VisibleItems.Single(row => row.Item.Id == tied.Id);
            resets = individualChanges = 0;
            await browser.ToggleFlagAsync(browser.SelectedItem, favorite: true);
            Check(resets == 0 && individualChanges == 2, "Library flag repositions one row without a full reset");
            Check(Order(alpha, tied, nested, beta, gamma) && browser.SelectedItem?.Item.Id == tied.Id,
                "Library favorite toggle moves one item and keeps it selected");
            browser.SortBy(LibrarySort.Favorite);
            Check(!browser.SortDescending && Order(nested, beta, gamma, alpha, tied), "Library non-favorites first");
            browser.SelectedFavoriteFilter = browser.FavoriteFilters.Single(filter => filter.Value == true);
            await browser.ToggleFlagAsync(browser.SelectedItem!, favorite: true);
            Check(Order(alpha) && browser.SelectedItem is null,
                "Library toggling out of the current filter clears selection without picking a neighbor");
            browser.ResetFilters();
            Check(Order(nested, beta, gamma, tied, alpha), "Library filter reset restores updated flag order");

            browser.SortBy(LibrarySort.Excluded);
            Check(browser.SortDescending && Order(beta, alpha, nested, gamma, tied), "Library random exclusions first");
            browser.SelectedItem = browser.VisibleItems.Single(row => row.Item.Id == nested.Id);
            await browser.ToggleFlagAsync(browser.SelectedItem, favorite: false);
            Check(Order(nested, beta, alpha, gamma, tied) && browser.SelectedItem?.Item.Id == nested.Id,
                "Library exclusion change moves the matching file despite duplicate names");
            browser.SortBy(LibrarySort.Excluded);
            Check(!browser.SortDescending && Order(alpha, gamma, tied, nested, beta), "Library random inclusion first");
            browser.SortBy(LibrarySort.Name);
            Check(!browser.SortDescending && Order(alpha, nested, beta, gamma, tied) &&
                browser.SelectedItem?.Item.Id == nested.Id, "Library returning to file name starts ascending");

            browser.SortBy(LibrarySort.Recent);
            browser.SelectedCategory = otherCategory;
            await browser.RefreshAsync();
            Check(browser.VisibleItems.Count == 1 && browser.VisibleItems[0].Item.Id == other.Id,
                "T17 category refresh does not mix category-scoped item state");
            browser.SelectedCategory = category;
            await browser.RefreshAsync();
            Check(browser.SortColumn == LibrarySort.Recent && browser.SortDescending && Order(alpha, tied, gamma, nested, beta)
                && browser.SelectedItem is null, "Library sort persists across categories without carrying over selection");
            // Change the sort and filter while the previous snapshot is still being loaded.
            browser.SelectedItem = browser.VisibleItems.Single(row => row.Item.Id == nested.Id);
            async Task<int> ChangeDuringRefresh(Func<Task> change)
            {
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var resume = new ManualResetEventSlim();
                int queries = 0;
                database.QueryObserver = _ =>
                {
                    queries++;
                    started.TrySetResult();
                    if (!resume.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("T17 delayed category read");
                };
                try
                {
                    var refresh = browser.RefreshAsync();
                    await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    var update = change();
                    resume.Set();
                    await Task.WhenAll(refresh, update);
                    return queries;
                }
                finally
                {
                    resume.Set();
                    database.QueryObserver = null;
                }
            }
            int queries = await ChangeDuringRefresh(() =>
            {
                browser.SortBy(LibrarySort.Excluded);
                browser.SearchText = "a";
                return Task.CompletedTask;
            });
            Check(queries == 1 && Order(nested, beta, alpha, gamma) &&
                ReferenceEquals(browser.SelectedItem, browser.VisibleItems[0]),
                "Library publishes one category snapshot with current sort, filter and selection");
            await ChangeDuringRefresh(() => browser.ToggleFlagAsync(browser.SelectedItem!, favorite: true));
            Check(browser.SelectedItem?.Item is { IsFavorite: true } updated && updated.Id == nested.Id &&
                updated == database.GetSessionItem(nested.Id) && Order(nested, beta, alpha, gamma),
                "Library refresh cannot overwrite a favorite changed while the previous snapshot was sorting");

            browser.ResetFilters();
            const long day = 86_400_000;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            database.SaveSettings(new(2));
            database.SetTemporaryExclusion(alpha.Id, true, now - day);
            database.SetTemporaryExclusion(beta.Id, true, now);
            database.SetTemporaryExclusion(tied.Id, true, now - 3 * day);
            await browser.RefreshAsync();
            LibraryFileRow Row(MediaItem item) => browser.VisibleItems.Single(row => row.Item.Id == item.Id);
            Check(Order(alpha, nested, beta, gamma, tied) &&
                Row(alpha) is { TemporarilyExcluded: true, ExclusionLabel: "기간 제외", Item.IsRandomExcluded: false } &&
                Row(alpha).ExcludedUntilUtc == now + day &&
                Row(beta) is { TemporarilyExcluded: true, ExclusionLabel: "랜덤 제외", Item.IsRandomExcluded: true } &&
                Row(tied) is { TemporarilyExcluded: false, ExclusionLabel: "랜덤 포함" },
                "Library exclusion order combines active periods and permanent flags, with permanent labels first");
            browser.SelectedExcludedFilter = browser.ExcludedFilters.Single(filter => filter.Value == true);
            Check(Order(alpha, nested, beta), "Library exclusion filter includes temporary exclusions");
            browser.SelectedExcludedFilter = browser.ExcludedFilters.Single(filter => filter.Value == false);
            Check(Order(gamma, tied) && browser.NextExclusionExpiryUtc == now + day,
                "Library tracks the earliest active expiry even when its row is filtered out");
            database.SetTemporaryExclusion(alpha.Id, true, now - 3 * day);
            await browser.RefreshAsync();
            Check(Order(alpha, gamma, tied) && browser.NextExclusionExpiryUtc == now + 2 * day &&
                !database.GetSessionItem(alpha.Id).IsRandomExcluded && database.GetSessionItem(beta.Id).IsRandomExcluded,
                "Library expiration restores a filtered row without changing permanent exclusion flags");
            var expired = Row(tied);
            browser.SelectedItem = expired;
            await browser.ToggleTemporaryAsync(expired);
            long? expires = database.GetTemporaryExclusion(tied.Id, now);
            Check(browser.ExclusionDays == 2 && expires is long timestamp && Order(alpha, gamma) &&
                browser.SelectedItem is null && browser.StatusMessage.Contains("2일") &&
                browser.StatusMessage.Contains(DateTimeOffset.FromUnixTimeMilliseconds(timestamp)
                    .ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")),
                "Library temporary exclusion reports the actual local expiry and reapplies the inclusion filter");

            browser.ResetFilters();
            database.SaveSettings(new(0));
            await browser.RefreshAsync();
            browser.SelectedItem = Row(tied);
            await browser.ToggleTemporaryAsync(expired);
            Check(database.GetTemporaryExclusion(tied.Id, now) == expires,
                "Library ignores a temporary exclusion request from a stale row");
            await browser.ToggleTemporaryAsync(browser.SelectedItem!);
            Check(browser.ExclusionDays == 0 && browser.StatusMessage.Contains("해제") &&
                browser.SelectedItem?.Item.Id == tied.Id && database.GetTemporaryExclusion(tied.Id, now) is null,
                "Library zero days still allows removing an existing temporary exclusion");
            await browser.ToggleTemporaryAsync(browser.SelectedItem!);
            Check(browser.StatusMessage.Contains("1일 이상") && database.GetTemporaryExclusion(tied.Id, now) is null,
                "Library zero days blocks creating a temporary exclusion");

            var empty = new Category(Guid.NewGuid(), "Empty", MediaType.Comic);
            database.SaveCategory(empty);
            database.SaveSettings(new(3));
            browser.SelectedCategory = empty;
            Check(browser.NextExclusionExpiryUtc is null, "Library clears the expiry timer when switching categories");
            await browser.RefreshAsync();
            Check(browser.VisibleItems.Count == 0 && browser.ExclusionDays == 3,
                "Library reads the exclusion period even for a category with no files");
            Check(database.GetItems(category.Id).Single(item => item.Id == alpha.Id).IsFavorite,
                "T17 browsing filters do not modify stored item flags");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
