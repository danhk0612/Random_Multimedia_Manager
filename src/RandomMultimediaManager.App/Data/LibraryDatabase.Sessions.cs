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
            ? ReadCandidates(selected) : null;
        return (-1, null, candidates);
    });

    public CandidateSnapshot GetSessionSnapshot() => GetSessionSnapshot(null);

    internal CandidateSnapshot GetSessionSnapshot(IReadOnlySet<Guid>? selected) =>
        ReadSession(() => ReadCandidates(selected));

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

    private CandidateSnapshot ReadCandidates(IReadOnlySet<Guid>? selected)
    {
        var all = GetCategories();
        // Preserve database order even when the selection was made in a different order.
        var categories = selected is null ? all : all.Where(c => selected.Contains(c.Id)).ToArray();
        var sources = categories.SelectMany(c => GetSources(c.Id)).ToArray();
        IReadOnlyList<MediaItem> items;
        Dictionary<Guid, long> history;
        if (categories.Count == all.Count)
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
                foreach (var (item, viewedAt) in GetLibraryItems(category.Id))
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
