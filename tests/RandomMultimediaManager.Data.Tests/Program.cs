using Microsoft.Data.Sqlite;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.Core;

if (args.Contains("--t18a1"))
{
    await T18A1Verification.RunAsync();
    return;
}

if (args.Contains("--t18a3"))
{
    await T18A3Verification.RunAsync();
    return;
}

int passed = 0;
void Check(bool condition, string message = "Assertion failed")
{
    if (!condition) throw new Exception(message);
}
void Reject(Action action)
{
    try { action(); }
    catch (Exception ex) when (ex is SqliteException or ArgumentException or InvalidOperationException) { return; }
    throw new Exception("Expected failure.");
}
void Run(string name, Action<string> action)
{
    string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rmm-test-" + Guid.NewGuid());
    Directory.CreateDirectory(directory);
    try { action(System.IO.Path.Combine(directory, "library.db")); passed++; Console.WriteLine("PASS: " + name); }
    finally { Directory.Delete(directory, recursive: true); }
}
SqliteConnection Connect(string path)
{
    var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        { DataSource = path, Pooling = false, ForeignKeys = true }.ToString());
    connection.Open(); return connection;
}
void Sql(SqliteConnection connection, string sql)
{
    using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
}
long Number(SqliteConnection connection, string sql)
{
    using var command = connection.CreateCommand(); command.CommandText = sql; return Convert.ToInt64(command.ExecuteScalar());
}
MediaItem Seed(LibraryDatabase db, string path = @"C:\Media\video.mp4", MediaType type = MediaType.Video)
{
    var category = new Category(Guid.NewGuid(), "Test", type);
    db.SaveCategory(category);
    var item = new MediaItem(Guid.NewGuid(), category.Id, type, path, path.ToUpperInvariant(), 1, 1);
    db.ApplyObservedItems(new[] { item }, Array.Empty<Guid>());
    return item;
}
VisitCommitRequest Visit(MediaItem item, long time = 1000, long position = 10, bool suppress = false) =>
    new(Guid.NewGuid(), item.Id, time, VisitOrigin.Random, suppress, PlaybackProgress.Video(position));

Run("initialization, settings persistence, pragmas, foreign keys", path =>
{
    using (var db = LibraryDatabase.Open(path))
    {
        Check(db.GetSettings() == new AppSettings());
        db.SaveSettings(new AppSettings(0, ResumeMode.FromStart));
        Reject(() => db.SaveSettings(new AppSettings(-1)));
    }
    using (var db = LibraryDatabase.Open(path)) Check(db.GetSettings() == new AppSettings(0, ResumeMode.FromStart));
    using var c = Connect(path);
    Check(Number(c, "PRAGMA user_version") == 3);
    Check(Number(c, "SELECT count(*) FROM AppSettings") == 1);
    using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA journal_mode";
    Check((string)cmd.ExecuteScalar()! == "wal");
    Check(Number(c, "PRAGMA foreign_keys") == 1);
    Reject(() => Sql(c, "INSERT INTO CategorySource VALUES('s','absent','x','X',1,1)"));
    Reject(() => Sql(c, "INSERT INTO AppSettings VALUES(2,7,'Resume')"));
    Reject(() => Sql(c, "UPDATE AppSettings SET HistoryExclusionDays=36501"));
});
Run("v2 to v3 preserves settings, flags, sources, history, receipts and resume position", path =>
{
    var settings = new AppSettings(17, ResumeMode.FromStart);
    MediaItem item;
    VisitCommitRequest visit;
    CategorySource source;
    using (var db = LibraryDatabase.Open(path))
    {
        item = Seed(db);
        source = db.AddSource(new(Guid.NewGuid(), item.CategoryId, @"C:\Media", @"C:\MEDIA"));
        db.SetFavorite(item.Id, true);
        db.SetRandomExcluded(item.Id, true);
        db.SaveSettings(settings);
        visit = Visit(item);
        Check(db.CommitVisit(visit).Status == CommitStatus.Committed);
    }
    // Recreate the previous release's populated schema inside this test's disposable database.
    using (var c = Connect(path)) Sql(c, "DROP TABLE TemporaryExclusion; PRAGMA user_version=2;");
    using (var db = LibraryDatabase.Open(path))
    {
        Check(db.GetSettings() == settings && db.GetSources(item.CategoryId).Single() == source);
        Check(db.GetSessionItem(item.Id) == (item with { IsFavorite = true, IsRandomExcluded = true }));
        Check(db.GetTemporaryExclusion(item.Id, 0) is null);
        Check(db.GetHistory(item.Id).Count == 1 && db.GetProgress(item.Id)!.Position.VideoPositionMs == 10);
        Check(db.CommitVisit(visit).Status == CommitStatus.AlreadyCommitted);
    }
    using var upgraded = Connect(path);
    Check(Number(upgraded, "PRAGMA user_version") == 3);
    Check(Number(upgraded, "SELECT count(*) FROM TemporaryExclusion") == 0);
    Reject(() => Sql(upgraded, $"INSERT INTO TemporaryExclusion VALUES('{item.Id:D}',-1)"));
    Reject(() => Sql(upgraded, "INSERT INTO TemporaryExclusion VALUES('absent',1)"));
});
Run("failed v2 to v3 migration rolls back table creation and version", path =>
{
    using (var db = LibraryDatabase.Open(path)) db.SaveSettings(new AppSettings(14));
    using (var c = Connect(path))
        Sql(c, "DROP TABLE TemporaryExclusion; PRAGMA user_version=2; PRAGMA ignore_check_constraints=ON; UPDATE AppSettings SET ResumeMode='Invalid';");
    Reject(() => { using var db = LibraryDatabase.Open(path); });
    using var check = Connect(path);
    Check(Number(check, "PRAGMA user_version") == 2);
    Check(Number(check, "SELECT count(*) FROM sqlite_schema WHERE name='TemporaryExclusion'") == 0);
    Check(Number(check, "SELECT HistoryExclusionDays FROM AppSettings WHERE Id=1") == 14);
});
Run("timed exclusion is per category, durable, reversible and independent of actual visits", path =>
{
    const long now = 1_800_000_000_000, day = 86_400_000;
    MediaItem a, b;
    using (var db = LibraryDatabase.Open(path))
    {
        a = Seed(db); b = Seed(db);
        foreach (var item in new[] { a, b })
            db.AddSource(new(Guid.NewGuid(), item.CategoryId, @"C:\Media", @"C:\MEDIA"));
        Check(db.SetTemporaryExclusion(a.Id, true, now) == now + 7 * day);
        Check(db.GetTemporaryExclusion(b.Id, now) is null);
        db.SaveSettings(new AppSettings(0));
    }
    using var reopened = LibraryDatabase.Open(path);
    var selected = new HashSet<Guid> { a.CategoryId, b.CategoryId };
    IReadOnlyList<MediaItem> Candidates(long t, WindowsPath? folder = null) =>
        CandidatePolicy.GetCandidates(reopened.GetSessionSnapshot(selected, folder), selected,
            new HashSet<Guid>(), new HashSet<string>(), t, reopened.GetSettings().HistoryExclusionDays);
    long until = now + 7 * day;
    Check(reopened.GetTemporaryExclusion(a.Id, until - 1) == until);
    Check(Candidates(until - 1).Single().Id == b.Id && Candidates(until).Count == 2);
    Check(Candidates(until - 1, WindowsPath.Normalize(@"C:\Media")).Single().Id == b.Id);
    Check(reopened.GetTemporaryExclusion(a.Id, until) is null);
    Check(reopened.GetSessionSnapshot(new HashSet<Guid> { b.CategoryId }).ExcludedUntil.Count == 0);
    Check(reopened.GetSessionSnapshot(selected, WindowsPath.Normalize(@"C:\Media\Sub")).ExcludedUntil.Count == 0);
    Reject(() => reopened.SetTemporaryExclusion(b.Id, true, now));
    Check(reopened.SetTemporaryExclusion(a.Id, false, now) is null && Candidates(now).Count == 2);
    reopened.SaveSettings(new AppSettings(1));
    reopened.SetRandomExcluded(a.Id, true);
    Check(reopened.SetTemporaryExclusion(a.Id, true, now) == now + day);
    Check(reopened.SetTemporaryExclusion(a.Id, false, now) is null && Candidates(now).Single().Id == b.Id);
    reopened.SetRandomExcluded(a.Id, false);
    Check(reopened.GetHistory(a.Id).Count == 0 && reopened.GetProgress(a.Id) is null);
    Check(reopened.CommitVisit(Visit(a, now)).Status == CommitStatus.Committed);
    Check(reopened.SetTemporaryExclusion(a.Id, true, now + day) == now + 2 * day);
    Check(Candidates(now + day).Single().Id == b.Id && Candidates(now + 2 * day).Count == 2);
    Check(reopened.GetHistory(a.Id).Count == 1 && reopened.GetProgress(a.Id)!.Position.VideoPositionMs == 10);
});
Run("category and source editing preserves items", path =>
{
    using var db = LibraryDatabase.Open(path);
    var item = Seed(db);
    var source = new CategorySource(Guid.NewGuid(), item.CategoryId, @"C:\Media", @"C:\MEDIA");
    Check(db.AddSource(source) == source);
    Check(db.AddSource(source with { Id = Guid.NewGuid(), IsEnabled = false }) == source);
    db.UpdateSource(source with { IsEnabled = false });
    Check(!db.GetSources(item.CategoryId).Single().IsEnabled);
    db.RemoveSource(source.Id);
    Check(!db.GetItems(item.CategoryId).Single().IsMissing);
    Reject(() => db.SaveCategory(new Category(item.CategoryId, "changed", MediaType.Comic)));
    Check(db.GetCategories().Single().MediaType == MediaType.Video);
    db.ApplyObservedItems(Array.Empty<MediaItem>(), new[] { item.Id });
    Reject(() => db.SaveCategory(new Category(item.CategoryId, "changed", MediaType.Comic)));
    var empty = new Category(Guid.NewGuid(), " Empty ", MediaType.Video);
    db.SaveCategory(empty); db.SaveCategory(empty with { MediaType = MediaType.Comic });
    Check(db.GetCategories().Single(x => x.Id == empty.Id).Name == "Empty");
});
Run("same-category uniqueness, cross-category independence, constraints", path =>
{
    using var db = LibraryDatabase.Open(path);
    var a = Seed(db); var b = Seed(db);
    db.SetFavorite(a.Id, true); db.SetRandomExcluded(a.Id, true);
    Check(!db.GetItems(b.CategoryId).Single().IsFavorite);
    using var c = Connect(path);
    Reject(() => Sql(c, $"INSERT INTO MediaItem SELECT 'duplicate',CategoryId,MediaType,Path,PathKey,FileSize,LastWriteTimeUtc,0,0,0 FROM MediaItem WHERE Id='{a.Id:D}'"));
    Reject(() => Sql(c, $"INSERT INTO PlaybackProgress VALUES('{a.Id:D}','Video',0,NULL,1,0)"));
    Reject(() => Sql(c, $"INSERT INTO PlaybackProgress VALUES('{a.Id:D}','Comic',0,0,NULL,0)"));
    var comic = Seed(db, @"C:\Media\comic.cbz", MediaType.Comic);
    Reject(() => Sql(c, $"INSERT INTO PlaybackProgress VALUES('{comic.Id:D}','Comic',0,NULL,NULL,0)"));
    Reject(() => Sql(c, $"INSERT INTO PlaybackProgress VALUES('{comic.Id:D}','Comic',0,1.1,NULL,0)"));
    db.SaveProgress(comic.Id, PlaybackProgress.Comic(3, 0.5), 100);
    Check(db.GetProgress(comic.Id)!.Position == PlaybackProgress.Comic(3, 0.5));
});
Run("visit retry after newer progress and restart, payload conflict", path =>
{
    VisitCommitRequest first;
    using (var db = LibraryDatabase.Open(path))
    {
        var item = Seed(db); first = Visit(item);
        Check(db.CommitVisit(first).Status == CommitStatus.Committed);
        Check(db.CommitVisit(first).Status == CommitStatus.AlreadyCommitted);
        Check(db.CommitVisit(Visit(item, 2000, 20)).Status == CommitStatus.Committed);
    }
    using var reopened = LibraryDatabase.Open(path);
    Check(reopened.CommitVisit(first).Status == CommitStatus.AlreadyCommitted);
    Check(reopened.GetProgress(first.ItemId)!.Position.VideoPositionMs == 20);
    Check(reopened.GetHistory(first.ItemId).Count == 2);
    foreach (var altered in new[] { first with { Progress = PlaybackProgress.Video(11) },
        first with { ViewedAtUtc = 1001 }, first with { Origin = VisitOrigin.Back },
        first with { SuppressHistory = true }, first with { ItemId = Guid.NewGuid() } })
        Check(reopened.CommitVisit(altered).Status == CommitStatus.Failed);
    Check(reopened.GetProgress(first.ItemId)!.Position.VideoPositionMs == 20);
});
Run("suppression is independent and has durable idempotency", path =>
{
    using var db = LibraryDatabase.Open(path); var item = Seed(db);
    Check(db.CommitVisit(Visit(item)).Status == CommitStatus.Committed);
    var suppressed = Visit(item, 2000, 20, true);
    Check(db.CommitVisit(suppressed).Status == CommitStatus.Committed);
    db.SaveProgress(item.Id, PlaybackProgress.Video(30), 3000);
    Check(db.CommitVisit(suppressed).Status == CommitStatus.AlreadyCommitted);
    Check(db.GetHistory(item.Id).Count == 1);
    Check(db.GetProgress(item.Id)!.Position.VideoPositionMs == 30);
    using var c = Connect(path); Check(Number(c, "SELECT count(*) FROM VisitCommit") == 2);
});
Run("visit failure rolls receipt, progress and history back", path =>
{
    using var db = LibraryDatabase.Open(path); var item = Seed(db);
    db.SaveProgress(item.Id, PlaybackProgress.Video(5), 500);
    using var c = Connect(path);
    Sql(c, "CREATE TRIGGER fail_history BEFORE INSERT ON ViewHistory BEGIN SELECT RAISE(ABORT,'injected'); END;");
    var request = Visit(item);
    Check(db.CommitVisit(request).Status == CommitStatus.Failed);
    Check(db.GetProgress(item.Id)!.Position.VideoPositionMs == 5);
    Check(Number(c, "SELECT count(*) FROM VisitCommit") == 0);
    Check(db.GetHistory(item.Id).Count == 0);
    Sql(c, "DROP TRIGGER fail_history;");
    Check(db.CommitVisit(request).Status == CommitStatus.Committed);
});
Run("missing and metadata replacement keep independent state", path =>
{
    using var db = LibraryDatabase.Open(path); var item = Seed(db);
    db.CommitVisit(Visit(item)); db.SetFavorite(item.Id, true);
    db.ApplyObservedItems(Array.Empty<MediaItem>(), new[] { item.Id });
    Check(db.GetProgress(item.Id) != null && db.GetHistory(item.Id).Count == 1);
    db.ApplyObservedItems(new[] { item with { Id = Guid.NewGuid() } }, Array.Empty<Guid>());
    Check(db.GetItems(item.CategoryId).Single().Id == item.Id && db.GetProgress(item.Id) != null);
    db.ApplyObservedItems(new[] { item with { FileSize = 2 } }, Array.Empty<Guid>());
    Check(db.GetProgress(item.Id) == null);
    Check(db.GetHistory(item.Id).Count == 1 && db.GetItems(item.CategoryId).Single().IsFavorite);
    Reject(() => db.ApplyObservedItems(new[] { item with { FileSize = 3 }, item with { CategoryId = Guid.NewGuid() } }, Array.Empty<Guid>()));
    Check(db.GetItems(item.CategoryId).Single().FileSize == 2);
});
Run("deletion atomically cleans captured categories and retries", path =>
{
    Guid operation = Guid.NewGuid(); MediaItem a; MediaItem b;
    using (var db = LibraryDatabase.Open(path))
    {
        a = Seed(db); b = Seed(db); var unrelated = Seed(db, @"C:\Media\other.mp4");
        foreach (var item in new[] { a,b,unrelated }) { db.CommitVisit(Visit(item)); db.SetFavorite(item.Id,true); db.SetRandomExcluded(item.Id,true); }
        using var c = Connect(path);
        Sql(c, "CREATE TRIGGER fail_deletion BEFORE INSERT ON AppliedDeletion BEGIN SELECT RAISE(ABORT,'injected'); END;");
        Check(db.ApplyDeletion(operation,a.PathKey,new[] {a.Id,b.Id}).Status == CommitStatus.Failed);
        Check(!db.GetItems(a.CategoryId).Single().IsMissing && db.GetHistory(a.Id).Count == 1);
        Check(Number(c,"SELECT count(*) FROM VisitCommit") == 3);
        Sql(c,"DROP TRIGGER fail_deletion;");
        Check(db.ApplyDeletion(operation,a.PathKey,new[] {a.Id,b.Id}).Status == CommitStatus.Committed);
        foreach (var item in new[] { a,b })
        {
            var stored = db.GetItems(item.CategoryId).Single();
            Check(stored.IsMissing && stored.IsFavorite && stored.IsRandomExcluded);
            Check(db.GetProgress(item.Id) == null && db.GetHistory(item.Id).Count == 0);
        }
        Check(db.GetHistory(unrelated.Id).Count == 1);
    }
    using var reopened = LibraryDatabase.Open(path);
    reopened.ApplyObservedItems(new[] { a }, Array.Empty<Guid>());
    reopened.SaveProgress(a.Id,PlaybackProgress.Video(99),9999);
    Check(reopened.ApplyDeletion(operation,a.PathKey,new[] {a.Id,b.Id}).Status == CommitStatus.AlreadyCommitted);
    Check(reopened.GetProgress(a.Id)!.Position.VideoPositionMs == 99);
    Check(!reopened.GetItems(a.CategoryId).Single().IsMissing);
});
Run("migration rollback preserves previous schema and version", path =>
{
    using var c = Connect(path);
    Sql(c,"CREATE TABLE Existing(Value TEXT); INSERT INTO Existing VALUES('keep'); PRAGMA user_version=1;");
    Reject(() =>
    {
        using var tx = c.BeginTransaction();
        LibraryDatabase.ApplyMigration(c,tx,"CREATE TABLE Partial(Id INTEGER); INSERT INTO Missing VALUES(1);",2);
        tx.Commit();
    });
    Check(Number(c,"PRAGMA user_version") == 1);
    Check(Number(c,"SELECT count(*) FROM Existing") == 1);
    Check(Number(c,"SELECT count(*) FROM sqlite_schema WHERE name='Partial'") == 0);
});
Run("initial migration failure leaves empty database", path =>
{
    using var c = Connect(path);
    using var stream = typeof(LibraryDatabase).Assembly.GetManifestResourceStream("SchemaV1.sql")!;
    using var reader = new StreamReader(stream);
    string sql = reader.ReadToEnd();
    Reject(() =>
    {
        using var tx = c.BeginTransaction();
        LibraryDatabase.ApplyMigration(c,tx,sql + "INSERT INTO Missing VALUES(1);",1); tx.Commit();
    });
    Check(Number(c,"PRAGMA user_version") == 0);
    Check(Number(c,"SELECT count(*) FROM sqlite_schema WHERE name NOT LIKE 'sqlite_%'") == 0);
});
Run("higher version refuses writes", path =>
{
    using (var db = LibraryDatabase.Open(path)) db.SaveSettings(new AppSettings(30));
    using (var c = Connect(path)) Sql(c,"PRAGMA user_version=4;");
    var before = File.ReadAllBytes(path);
    Reject(() => { using var db = LibraryDatabase.Open(path); });
    Check(before.AsSpan().SequenceEqual(File.ReadAllBytes(path)));
});
Run("unknown unversioned schema preserved", path =>
{
    using (var c = Connect(path)) Sql(c,"CREATE TABLE Existing(Id INTEGER);");
    Reject(() => { using var db = LibraryDatabase.Open(path); });
    using var check = Connect(path);
    Check(Number(check,"PRAGMA user_version") == 0);
    Check(Number(check,"SELECT count(*) FROM sqlite_schema WHERE name='Existing'") == 1);
});
Run("concurrent duplicate requests create one history row", path =>
{
    using var db = LibraryDatabase.Open(path); var item = Seed(db); var request = Visit(item);
    var results = Enumerable.Range(0,20).Select(_ => Task.Run(() => db.CommitVisit(request))).ToArray();
    Task.WaitAll(results);
    Check(results.Count(x => x.Result.Status == CommitStatus.Committed) == 1);
    Check(results.Count(x => x.Result.Status == CommitStatus.AlreadyCommitted) == 19);
    Check(db.GetHistory(item.Id).Count == 1);
});
Console.WriteLine($"PASS: {passed} SQLite integration scenarios");

await T06Verification.RunAsync();

await T12Verification.RunAsync();

await T15Verification.RunAsync();

await T17Verification.RunAsync();

await T18A1Verification.RunAsync();
await T18A3Verification.RunAsync();

await T18A4Verification.RunAsync();
