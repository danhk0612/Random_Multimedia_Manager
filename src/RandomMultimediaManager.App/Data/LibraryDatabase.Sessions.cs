using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Data;

public enum VisitCommitCheck { NotCommitted, Committed, PayloadMismatch }
public sealed partial class LibraryDatabase
{
    // Read-only confirmation: suppressed visits cannot be checked through ViewHistory.
    public VisitCommitCheck CheckVisitCommit(VisitCommitRequest request)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var hash = Scalar(null, "SELECT PayloadHash FROM VisitCommit WHERE VisitId=$id;",
                ("$id", Id(request.VisitId))) as byte[];
            return hash is null ? VisitCommitCheck.NotCommitted
                : hash.AsSpan().SequenceEqual(VisitPayload.Hash(request))
                    ? VisitCommitCheck.Committed : VisitCommitCheck.PayloadMismatch;
        }
    }

    internal MediaItem GetSessionItem(Guid itemId) =>
        Read("SELECT * FROM MediaItem WHERE Id=$id;", ReadItem, ("$id", Id(itemId))).Single();

    // A manual visit may be outside the random selection. Only read candidates after Forward runs out.
    internal (int Index, MediaItem? Item, CandidateSnapshot? Candidates) GetSessionNeighbor(
        SessionPath path, int direction) => ReadSession(() =>
    {
        MediaItem? item = null;
        HashSet<Guid>? missing = null;
        int index = path.FindNeighbor(direction, id =>
        {
            if (missing?.Contains(id) == true) return true;
            item = GetSessionItem(id);
            if (!item.IsMissing) return false;
            (missing ??= []).Add(id);
            return true;
        });
        if (index >= 0) return (index, item, (CandidateSnapshot?)null);
        var selected = path.Selected;
        var candidates = direction == 1 && path.CanInsert && selected.Count != 0
            ? ReadCandidates(selected, path.RandomFolder) : null;
        return (-1, null, candidates);
    });

    public CandidateSnapshot GetSessionSnapshot() => GetSessionSnapshot(null);

    internal CandidateSnapshot GetSessionSnapshot(IReadOnlySet<Guid>? selected, WindowsPath? folder = null) =>
        ReadSession(() => ReadCandidates(selected, folder));

    public IReadOnlyList<Category> GetFolderCategories(WindowsPath folder) =>
        ReadSession(() => ReadFolderScope(GetCategories(), WindowsPath.Normalize(folder.Path)).Categories);

    // Keep neighbor selection and any random fallback in one snapshot, released before media preparation.
    private T ReadSession<T>(Func<T> read)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Execute(null, "BEGIN DEFERRED;");
            try
            {
                var result = read();
                Execute(null, "COMMIT;");
                return result;
            }
            catch { Execute(null, "ROLLBACK;"); throw; }
        }
    }

    // A nested source alone does not register its parent. Once the folder is covered,
    // each overlapping source still contributes only what its own recursion policy permits.
    private (List<Category> Categories, List<CategorySource> Sources) ReadFolderScope(
        IEnumerable<Category> categories, WindowsPath folder)
    {
        var matches = new List<Category>();
        var sources = new List<CategorySource>();
        string prefix = folder.PathKey.TrimEnd('\\') + "\\";
        bool Covers(CategorySource source) => source.RootPathKey == folder.PathKey
            || (source.IncludeSubdirectories && CandidatePolicy.Includes(source, folder.PathKey));
        foreach (var category in categories.Where(c => c.IsEnabled))
        {
            var active = GetSources(category.Id).Where(s => s.IsEnabled).ToArray();
            if (!active.Any(Covers)) continue;
            matches.Add(category);
            sources.AddRange(active.Where(s => Covers(s) || s.RootPathKey.StartsWith(prefix, StringComparison.Ordinal)));
        }
        return (matches, sources);
    }

    private IReadOnlyList<(MediaItem Item, long? LastViewedAtUtc)> ReadFolderItems(Guid categoryId, WindowsPath folder)
    {
        // PathKey uses BINARY collation. The character after '\' is ']', so this indexed
        // half-open range matches a complete directory prefix, even with %, _ or [ in names.
        string root = folder.PathKey.TrimEnd('\\');
        return Read("""
            SELECT m.*, (SELECT MAX(h.ViewedAtUtc) FROM ViewHistory h WHERE h.MediaItemId = m.Id)
            FROM MediaItem m WHERE m.CategoryId = $id AND m.PathKey >= $start AND m.PathKey < $end
            ORDER BY m.Id;
            """, r => (ReadItem(r), r.IsDBNull(10) ? (long?)null : r.GetInt64(10)),
            ("$id", Id(categoryId)), ("$start", root + "\\"), ("$end", root + "]"));
    }

    private CandidateSnapshot ReadCandidates(IReadOnlySet<Guid>? selected, WindowsPath? folder)
    {
        var all = GetCategories();
        // Preserve database order even when the selection was made in a different order.
        var categories = selected is null ? all : all.Where(c => selected.Contains(c.Id)).ToArray();
        IReadOnlyList<CategorySource> sources;
        if (folder is null) sources = categories.SelectMany(c => GetSources(c.Id)).ToArray();
        else (categories, sources) = ReadFolderScope(categories, folder);
        IReadOnlyList<MediaItem> items;
        Dictionary<Guid, long> history;
        if (folder is null && categories.Count == all.Count)
        {
            items = categories.SelectMany(c => GetItems(c.Id)).ToArray();
            history = Read("SELECT MediaItemId,MAX(ViewedAtUtc) FROM ViewHistory GROUP BY MediaItemId;",
                r => (Id: Guid.Parse(r.GetString(0)), Time: r.GetInt64(1)))
                .ToDictionary(x => x.Id, x => x.Time);
        }
        else
        {
            var scoped = new List<MediaItem>();
            history = [];
            foreach (var category in categories)
            {
                var rows = folder is null ? GetLibraryItems(category.Id) : ReadFolderItems(category.Id, folder);
                foreach (var (item, viewedAt) in rows)
                {
                    scoped.Add(item);
                    if (viewedAt is long time) history.Add(item.Id, time);
                }
            }
            items = scoped;
        }
        return new(categories, sources, items, history);
    }
}
