namespace RandomMultimediaManager.App.Data;

public sealed partial class LibraryDatabase
{
    // A manual exclusion is independent of history: it never creates a visit or
    // changes the resume position. The duration is fixed when the user applies it.
    internal long? SetTemporaryExclusion(Guid itemId, bool exclude, long nowUtc) =>
        Write<long?>(transaction =>
        {
            RequireDeletionItemWritable(transaction, itemId);
            if (!exclude)
            {
                Execute(transaction, "DELETE FROM TemporaryExclusion WHERE MediaItemId=$id;", ("$id", Id(itemId)));
                return null;
            }
            var days = (long)Scalar(transaction, "SELECT HistoryExclusionDays FROM AppSettings WHERE Id=1;")!;
            if (days == 0) throw new InvalidOperationException("감상 설정에서 최근 감상 제외 기간을 1일 이상으로 지정하세요.");
            var until = DateTimeOffset.FromUnixTimeMilliseconds(nowUtc).AddDays(days).ToUnixTimeMilliseconds();
            RequireOne(Execute(transaction, """
                INSERT INTO TemporaryExclusion(MediaItemId,ExpiresAtUtc) VALUES($id,$until)
                ON CONFLICT(MediaItemId) DO UPDATE SET ExpiresAtUtc=excluded.ExpiresAtUtc;
                """, ("$id", Id(itemId)), ("$until", until)));
            return until;
        });

    internal long? GetTemporaryExclusion(Guid itemId, long nowUtc)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return Scalar(null, """
                SELECT ExpiresAtUtc FROM TemporaryExclusion WHERE MediaItemId=$id AND ExpiresAtUtc>$now;
                """, ("$id", Id(itemId)), ("$now", nowUtc)) as long?;
        }
    }
}
