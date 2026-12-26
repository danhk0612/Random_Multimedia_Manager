using Microsoft.Data.Sqlite;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Data;

public sealed partial class LibraryDatabase
{
    private List<T> Read<T>(string sql, Func<SqliteDataReader, T> map,
        params (string Name, object? Value)[] parameters)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            using var command = Command(null, sql, parameters);
            using var reader = command.ExecuteReader();
            var result = new List<T>();
            while (reader.Read()) result.Add(map(reader));
            return result;
        }
    }
    private static CategorySource ReadSource(SqliteDataReader r) => new(
        Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), r.GetString(2), r.GetString(3),
        r.GetBoolean(4), r.GetBoolean(5));
    public IReadOnlyList<Category> GetCategories() => Read("SELECT * FROM Category ORDER BY Name,Id;",
        r => new Category(Guid.Parse(r.GetString(0)), r.GetString(1),
            Enum.Parse<MediaType>(r.GetString(2)), r.GetBoolean(3)));
    public IReadOnlyList<CategorySource> GetSources(Guid categoryId) => Read(
        "SELECT * FROM CategorySource WHERE CategoryId=$id ORDER BY Id;", ReadSource, ("$id", Id(categoryId)));
    private static MediaItem ReadItem(SqliteDataReader r) => new(
        Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)), Enum.Parse<MediaType>(r.GetString(2)),
        r.GetString(3), r.GetString(4), r.GetInt64(5), r.GetInt64(6), r.GetBoolean(7),
        r.GetBoolean(8), r.GetBoolean(9));
    public IReadOnlyList<MediaItem> GetItems(Guid categoryId) => Read(
        "SELECT * FROM MediaItem WHERE CategoryId=$id ORDER BY Id;", ReadItem, ("$id", Id(categoryId)));

    // One SQLite read snapshot. IX_History_ItemTime supplies the latest visit for each listed item.
    internal IReadOnlyList<(MediaItem Item, long? LastViewedAtUtc)> GetLibraryItems(Guid categoryId) => Read(
        """
        SELECT m.Id, m.CategoryId, m.MediaType, m.Path, m.PathKey, m.FileSize, m.LastWriteTimeUtc,
               m.IsFavorite, m.IsRandomExcluded, m.IsMissing,
               (SELECT MAX(h.ViewedAtUtc) FROM ViewHistory h WHERE h.MediaItemId = m.Id)
        FROM MediaItem m WHERE m.CategoryId = $id ORDER BY m.Id;
        """, r => (ReadItem(r), r.IsDBNull(10) ? (long?)null : r.GetInt64(10)), ("$id", Id(categoryId)));

    // A single snapshot also supplies the configured duration for an empty category.
    // The browser sorts by file name or metadata, so it needs no SQL sort by random-session ID.
    internal (List<T> Rows, int ExclusionDays) GetLibraryRows<T>(Guid categoryId, Func<MediaItem, long?, long?, T> project)
    {
        const string sql = """
            SELECT s.HistoryExclusionDays, m.Id, m.MediaType, m.Path, m.PathKey, m.FileSize, m.LastWriteTimeUtc,
                   m.IsFavorite, m.IsRandomExcluded, m.IsMissing,
                   CASE WHEN EXISTS(SELECT 1 FROM ViewHistory) THEN
                       (SELECT MAX(h.ViewedAtUtc) FROM ViewHistory h WHERE h.MediaItemId = m.Id)
                   END,
                   CASE WHEN EXISTS(SELECT 1 FROM TemporaryExclusion) THEN
                       (SELECT e.ExpiresAtUtc FROM TemporaryExclusion e WHERE e.MediaItemId = m.Id)
                   END
            FROM AppSettings s LEFT JOIN MediaItem m ON m.CategoryId = $id WHERE s.Id = 1;
            """;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            using var command = Command(null, sql, ("$id", Id(categoryId)));
            using var r = command.ExecuteReader();
            if (!r.Read()) throw new InvalidOperationException("감상 설정을 찾을 수 없습니다.");
            int days = r.GetInt32(0);
            if (r.IsDBNull(1)) return ([], days);

            // The composite foreign key guarantees one media type per category in this snapshot.
            var type = Enum.Parse<MediaType>(r.GetString(2));
            var rows = new List<T>();
            do
            {
                var item = new MediaItem(Guid.Parse(r.GetString(1)), categoryId, type, r.GetString(3), r.GetString(4),
                    r.GetInt64(5), r.GetInt64(6), r.GetBoolean(7), r.GetBoolean(8), r.GetBoolean(9));
                rows.Add(project(item, r.IsDBNull(10) ? null : r.GetInt64(10), r.IsDBNull(11) ? null : r.GetInt64(11)));
            } while (r.Read());
            return (rows, days);
        }
    }

    public IReadOnlyList<ViewHistory> GetHistory(Guid itemId) => Read(
        "SELECT * FROM ViewHistory WHERE MediaItemId=$id ORDER BY ViewedAtUtc,VisitId;",
        r => new ViewHistory(Guid.Parse(r.GetString(0)), Guid.Parse(r.GetString(1)),
            r.GetInt64(2), Enum.Parse<VisitOrigin>(r.GetString(3))), ("$id", Id(itemId)));
    public StoredProgress? GetProgress(Guid itemId) => Read(
        "SELECT * FROM PlaybackProgress WHERE MediaItemId=$id;", r => new StoredProgress(
            new PlaybackProgress(Enum.Parse<MediaType>(r.GetString(1)),
                r.IsDBNull(2) ? null : r.GetInt32(2), r.IsDBNull(3) ? null : r.GetDouble(3),
                r.IsDBNull(4) ? null : r.GetInt64(4)), r.GetInt64(5)), ("$id", Id(itemId))).SingleOrDefault();
    public AppSettings GetSettings() => Read("SELECT HistoryExclusionDays,ResumeMode FROM AppSettings WHERE Id=1;",
        r => new AppSettings(r.GetInt32(0), Enum.Parse<ResumeMode>(r.GetString(1)))).Single();
}
