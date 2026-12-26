using Microsoft.Data.Sqlite;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.Core;

internal static class T06Verification
{
    static Guid Id() => Guid.NewGuid();
    static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    static async Task Expect(Task<SessionResult> task, SessionStatus status = SessionStatus.Completed)
    { var result = await task; Check(result.Status == status, $"Expected {status}: {result}"); }

    public static async Task RunAsync()
    {
        await Scenario("four visits, suppression, past history and progress", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            var first = f.C.View.ActiveToken!;
            await Expect(f.C.SetSuppressedAsync(Id(), first, true));
            f.P.Last!.Position = PlaybackProgress.Video(321);
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id));
            Check(f.Db.GetHistory(f.A.Id).Count == 0 && f.Db.GetProgress(f.A.Id)!.Position.VideoPositionMs == 321, "suppression independent of progress");
            await Expect(f.C.PreviousAsync(Id()));
            Check(!f.C.View.Pending!.SuppressHistory, "Back suppression reset");
            Check(!f.C.ObserveProgress(first, PlaybackProgress.Video(8)), "stale visit callback");
            await Expect(f.C.NextAsync(Id()));
            await Expect(f.C.LeaveAsync(Id()));
            var histories = f.Db.GetHistory(f.A.Id).Concat(f.Db.GetHistory(f.B.Id)).ToArray();
            Check(histories.Length == 3 && histories.Select(h => h.VisitId).Distinct().Count() == 3, "four visits, one suppressed");
            Check(histories.Any(h => h.Origin == VisitOrigin.Back) && histories.Any(h => h.Origin == VisitOrigin.Forward), "visit origins");
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            await Expect(f.C.SetSuppressedAsync(Id(), f.C.View.ActiveToken!, true));
            await Expect(f.C.LeaveAsync(Id()));
            Check(f.Db.GetHistory(f.A.Id).Count == 1, "past history retained");
            Check(f.P.Live == 0 && f.P.MaxLive <= 2, "owners released");
        });
        await Scenario("manual insertion / no-op / Forward ignores random filters", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            var first = f.C.View.Pending;
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id), SessionStatus.NoOp);
            Check(first == f.C.View.Pending, "same current no-op");
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id));
            await Expect(f.C.PreviousAsync(Id()));
            await Expect(f.C.OpenManualAsync(Id(), f.D.Id));
            Check(f.C.View.Slots.Select(x => x.ItemId).SequenceEqual(new[] { f.A.Id, f.D.Id, f.B.Id }), "Forward preserved");
            f.Db.SetRandomExcluded(f.B.Id, true);
            f.Db.SaveCategory(f.Category with { IsEnabled = false });
            f.Db.RemoveSource(f.Source.Id);
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Pending!.ItemId == f.B.Id, "Forward bypasses filters");
            await Expect(f.C.NextAsync(Id()), SessionStatus.SelectionRequired);
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("P3 scoped candidate order, history and isolation match full snapshot", async f =>
        {
            var second = new Category(Id(), "Another", MediaType.Video);
            var outside = new Category(Id(), "Outside", MediaType.Video);
            f.Db.SaveCategory(second);
            f.Db.SaveCategory(outside);
            f.Db.AddSource(new(Id(), second.Id, @"C:\Media", @"C:\MEDIA"));
            f.Db.AddSource(new(Id(), outside.Id, @"C:\Media", @"C:\MEDIA"));
            var samePath = f.A with { Id = Id(), CategoryId = second.Id };
            var other = f.D with { Id = Id(), CategoryId = outside.Id };
            f.Db.ApplyObservedItems([samePath, other], []);
            f.Db.SetRandomExcluded(f.B.Id, true);
            f.Db.CommitVisit(new(Id(), f.D.Id, f.Now - 1, VisitOrigin.Manual, false, PlaybackProgress.Video(1)));
            f.Db.CommitVisit(new(Id(), f.D.Id, f.Now - 864000000, VisitOrigin.Manual, false, PlaybackProgress.Video(2)));
            f.Db.CommitVisit(new(Id(), other.Id, f.Now, VisitOrigin.Manual, false, PlaybackProgress.Video(3)));
            var selected = new HashSet<Guid> { f.Category.Id, second.Id };
            var full = f.Db.GetSessionSnapshot();
            var scoped = f.Db.GetSessionSnapshot(selected);
            Check(scoped.Categories.SequenceEqual(full.Categories.Where(c => selected.Contains(c.Id)))
                && scoped.Sources.SequenceEqual(full.Sources.Where(s => selected.Contains(s.CategoryId)))
                && scoped.Items.SequenceEqual(full.Items.Where(i => selected.Contains(i.CategoryId)))
                && scoped.LastViewed.Count == 1 && scoped.LastViewed[f.D.Id] == f.Now - 1,
                "only selected rows and latest history in original order");
            var seen = new HashSet<Guid>();
            var blocked = new HashSet<string>();
            IEnumerable<Guid> Candidates(CandidateSnapshot snapshot) =>
                CandidatePolicy.GetCandidates(snapshot, selected, seen, blocked, f.Now).Select(i => i.Id);
            Check(Candidates(scoped).SequenceEqual(Candidates(full))
                && Candidates(scoped).SequenceEqual([samePath.Id, f.A.Id]), "same path keeps both item IDs");
            seen.Add(samePath.Id);
            Check(Candidates(scoped).SequenceEqual([f.A.Id]), "seen applies to item ID");
            blocked.Add(f.A.PathKey);
            f.Db.SetDeletionIsolation(blocked, false, false);
            await Expect(f.C.StartRandomAsync(Id(), selected), SessionStatus.NoCandidates);
            f.Db.SetDeletionIsolation([], false, true);
            await Expect(f.C.StartRandomAsync(Id(), selected), SessionStatus.CommitUnknown);
            f.Db.SetDeletionIsolation([], false, false);
            await Expect(f.C.StartRandomAsync(Id(), selected));
            Check(f.C.View.Pending!.ItemId == samePath.Id, "first candidate");
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Pending!.ItemId == f.A.Id, "next candidate");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("folder registration, overlapping sources and literal path boundaries", async f =>
        {
            var folder = WindowsPath.Normalize(@"c:\Media\한글 100%_[] O'Brien\");
            var child = WindowsPath.Normalize(folder.Path + @"\한 단계");
            Category Add(string name, WindowsPath root, bool recursive, bool enabled = true)
            {
                var category = new Category(Id(), name, MediaType.Comic, enabled);
                f.Db.SaveCategory(category);
                f.Db.AddSource(new(Id(), category.Id, root.Path, root.PathKey, recursive));
                return category;
            }
            var comic = Add("Comic", folder, false);
            var nestedOnly = Add("Nested only", child, true);
            Add("Direct files only", WindowsPath.Normalize(@"C:\Media"), false);
            Add("Inactive category", folder, true, false);
            var inactive = new Category(Id(), "Inactive source", MediaType.Video);
            f.Db.SaveCategory(inactive);
            f.Db.AddSource(new(Id(), inactive.Id, folder.Path, folder.PathKey, IsEnabled: false));
            f.Db.AddSource(new(Id(), comic.Id, child.Path, child.PathKey, false));
            f.Db.AddSource(new(Id(), f.Category.Id, @"\\server\other\", @"\\SERVER\OTHER\"));
            MediaItem Item(Category category, string path) => new(Id(), category.Id, category.MediaType,
                path, WindowsPath.Normalize(path).PathKey, 1, 0);
            var direct = Item(comic, folder.Path + @"\01.cbz");
            var nested = Item(comic, child.Path + @"\02.zip");
            var video = Item(f.Category, child.Path + @"\영상.mp4");
            var viewed = Item(f.Category, folder.Path + @"\봤음.mp4");
            var excluded = Item(f.Category, folder.Path + @"\제외.mp4");
            var missing = Item(f.Category, folder.Path + @"\없음.mp4");
            f.Db.ApplyObservedItems([direct, nested, video, viewed, excluded, missing,
                Item(comic, child.Path + @"\비재귀\03.cbz"), Item(nestedOnly, child.Path + @"\04.cbz"),
                Item(f.Category, folder.Path + @"2\형제.mp4"), Item(f.Category, @"C:\Media\한글 100abcX[] O'Brien\다른.mp4")], []);
            f.Db.ApplyObservedItems([], [missing.Id]);
            f.Db.SetRandomExcluded(excluded.Id, true);
            f.Db.CommitVisit(new(Id(), viewed.Id, f.Now, VisitOrigin.Manual, false, PlaybackProgress.Video(2)));

            var matches = f.Db.GetFolderCategories(folder);
            Check(matches.Select(c => c.Id).ToHashSet().SetEquals([comic.Id, f.Category.Id]), "only covering active sources");
            var selected = f.Db.GetCategories().Select(c => c.Id).ToHashSet();
            var snapshot = f.Db.GetSessionSnapshot(selected, folder);
            Check(snapshot.Sources.Count == 3 && snapshot.Items.Count == 7 && snapshot.LastViewed[viewed.Id] == f.Now,
                "scoped query skips siblings, unrelated roots and unregistered categories");
            var candidates = CandidatePolicy.GetCandidates(snapshot, selected, new HashSet<Guid>(), new HashSet<string>(), f.Now);
            Check(candidates.Select(i => i.Id).ToHashSet().SetEquals([direct.Id, nested.Id, video.Id]),
                "registered recursive video and direct comics with nested nonrecursive source");
            await Expect(f.C.StartFolderAsync(Id(), [nestedOnly.Id], folder), SessionStatus.NoCandidates);
            await Expect(f.C.StartFolderAsync(Id(), [f.Category.Id], folder));
            Check(f.C.View.Pending!.ItemId == video.Id, "one category in a mixed folder");
            await Expect(f.C.NextAsync(Id()), SessionStatus.NoCandidates);
            await Expect(f.C.LeaveAsync(Id()));
            f.Db.SaveSettings(new(0));
            await Expect(f.C.StartFolderAsync(Id(), matches.Select(c => c.Id), folder));
            await Expect(f.C.NextAsync(Id()));
            await Expect(f.C.NextAsync(Id()));
            await Expect(f.C.NextAsync(Id()));
            await Expect(f.C.NextAsync(Id()), SessionStatus.NoCandidates);
            Check(f.C.View.Seen.SetEquals([direct.Id, nested.Id, video.Id, viewed.Id]), "mixed folder honors zero-day setting");
            await Expect(f.C.LeaveAsync(Id()));
            var directSource = f.Db.GetSources(comic.Id).Single(s => s.RootPathKey == folder.PathKey);
            f.Db.RemoveSource(directSource.Id);
            await Expect(f.C.StartFolderAsync(Id(), [comic.Id], folder), SessionStatus.NoCandidates);
        });
        await Scenario("folder scope survives failed saves, manual visits, Forward and deletion", async f =>
        {
            var folder = WindowsPath.Normalize(@"C:\MEDIA\여행");
            MediaItem Item(string name) => f.A with
            {
                Id = Id(), Path = folder.Path + "\\" + name, PathKey = folder.PathKey + "\\" + name.ToUpperInvariant()
            };
            var inside = new[] { Item("1.mp4"), Item(@"아래\2.mp4"), Item("3.mp4") };
            f.Db.ApplyObservedItems(inside, []);
            await Expect(f.C.StartFolderAsync(Id(), [f.Category.Id], folder));
            var first = f.C.View.Pending!;
            Check(f.DrawCounts.Single() == 3, "all-category path still scoped");
            f.FailCommit = true;
            await Expect(f.C.NextAsync(Id()), SessionStatus.SaveFailed);
            Check(f.C.View.Pending == first, "failed save retains visit");
            f.FailCommit = false;
            await Expect(f.C.RetryAsync(Id()));
            var second = f.C.View.Pending!;
            await Expect(f.C.PreviousAsync(Id()));
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Pending!.ItemId == second.ItemId && f.C.View.Pending.Origin == VisitOrigin.Forward,
                "manual item outside folder preserves Forward");
            await Expect(f.C.ReportDeletionAsync(Id(), f.C.View.Slots[f.C.View.Cursor].PathKey, DeletionOutcome.Succeeded));
            await Expect(f.C.NextAsync(Id()));
            var last = f.C.View.Pending!;
            Check(inside.Select(i => i.Id).ToHashSet().SetEquals([first.ItemId, second.ItemId, last.ItemId]),
                "random fallback after deletion stays inside folder");
            await Expect(f.C.StartFolderAsync(Id(), [f.Category.Id], WindowsPath.Normalize(@"D:\unregistered")), SessionStatus.NoCandidates);
            await Expect(f.C.NextAsync(Id()), SessionStatus.NoCandidates);
            Check(f.C.View.Pending == last, "failed restart keeps exhausted folder session");
            f.Db.SetRandomExcluded(last.ItemId, true);
            await Expect(f.C.StartRandomAsync(Id(), [f.Category.Id]));
            Check(f.C.View.Pending!.ItemId == f.B.Id || f.C.View.Pending.ItemId == f.D.Id,
                "ordinary restart uses full category");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("P5 manual and duplicate visits use point reads, skipping missing slots", async f =>
        {
            var queries = new List<string>();
            f.Db.QueryObserver = queries.Add;
            foreach (var item in new[] { f.A, f.B, f.A, f.D })
                await Expect(f.C.OpenManualAsync(Id(), item.Id));
            await Expect(f.C.PreviousAsync(Id()));
            Check(f.C.View.Cursor == 2 && f.C.View.Pending!.ItemId == f.A.Id, "nearest duplicate");
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Cursor == 3 && f.C.View.Pending!.Origin == VisitOrigin.Forward, "forward from duplicate");
            Check(!queries.Any(sql => sql.Contains("FROM Category") || sql.Contains("FROM ViewHistory"))
                && queries.Count(sql => sql == "SELECT * FROM MediaItem WHERE Id=$id;") == 6,
                "one item lookup per command without candidate reads");
            f.Db.ApplyObservedItems([], [f.A.Id]);
            queries.Clear();
            await Expect(f.C.PreviousAsync(Id()));
            Check(f.C.View.Cursor == 1 && f.C.View.Pending!.ItemId == f.B.Id, "missing back skipped");
            var current = f.C.View.Pending;
            await Expect(f.C.PreviousAsync(Id()), SessionStatus.NoPrevious);
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id), SessionStatus.Failed);
            await Expect(f.C.OpenManualAsync(Id(), Id()), SessionStatus.Failed);
            Check(f.C.View.Pending == current && f.C.View.Cursor == 1, "missing or unknown target retains visit");
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Cursor == 3 && f.C.View.Pending!.ItemId == f.D.Id, "missing forward skipped");
            f.Db.ApplyObservedItems([], [f.B.Id]);
            queries.Clear();
            await Expect(f.C.PreviousAsync(Id()), SessionStatus.NoPrevious);
            Check(queries.Count(sql => sql == "SELECT * FROM MediaItem WHERE Id=$id;") == 2,
                "each distinct missing ID checked once in this snapshot");
            f.Db.ApplyObservedItems([f.A], []);
            await Expect(f.C.PreviousAsync(Id()));
            Check(f.C.View.Cursor == 2, "next command sees reappeared ID");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("P5 skip deleted slots but never bypass an isolated neighbor", async f =>
        {
            foreach (var item in new[] { f.A, f.B, f.D })
                await Expect(f.C.OpenManualAsync(Id(), item.Id));
            await Expect(f.C.ReportDeletionAsync(Id(), f.B.PathKey, DeletionOutcome.Succeeded));
            f.Db.ApplyDeletion(Id(), f.B.PathKey, [f.B.Id]);
            f.Db.ApplyObservedItems([f.B], []);
            Check(!f.Db.GetSessionItem(f.B.Id).IsMissing, "reappeared file still has a deleted session slot");
            f.Db.SetDeletionIsolation([f.A.PathKey], false, false);
            var current = f.C.View.Pending;
            await Expect(f.C.PreviousAsync(Id()), SessionStatus.Failed);
            Check(f.C.View.Pending == current && f.C.View.Cursor == 2, "blocked neighbor preserves visit");
            f.Db.SetDeletionIsolation([], false, false);
            await Expect(f.C.PreviousAsync(Id()));
            Check(f.C.View.Cursor == 0 && f.C.View.Pending!.ItemId == f.A.Id, "back skips deleted ID");
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Cursor == 2 && f.C.View.Pending!.ItemId == f.D.Id, "forward skips deleted ID");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("P5 missing Forward falls back to random and respects exhaustion", async f =>
        {
            await Expect(f.C.StartRandomAsync(Id(), [f.Category.Id]));
            var first = f.C.View.Pending!.ItemId;
            await Expect(f.C.NextAsync(Id()));
            var second = f.C.View.Pending!.ItemId;
            await Expect(f.C.PreviousAsync(Id()));
            f.Db.ApplyObservedItems([], [second]);
            var queries = new List<string>();
            f.Db.QueryObserver = queries.Add;
            await Expect(f.C.NextAsync(Id()));
            var visit = f.C.View.Pending!;
            Check(visit.Origin == VisitOrigin.Random && visit.ItemId != first && visit.ItemId != second
                && f.DrawCounts.SequenceEqual([3, 2, 1]), "fresh draw only after skipping Forward");
            Check(queries.Count(sql => sql == "BEGIN DEFERRED;") == 1, "one snapshot spans Forward and draw");
            await Expect(f.C.NextAsync(Id()), SessionStatus.NoCandidates);
            Check(f.C.View.Pending == visit && f.C.View.Cursor == 1, "exhaustion keeps inserted visit");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("P3 Forward preserves manual visits outside random selection", async f =>
        {
            var outside = new Category(Id(), "Manual", MediaType.Video);
            f.Db.SaveCategory(outside);
            var other = f.D with { Id = Id(), CategoryId = outside.Id };
            f.Db.ApplyObservedItems([other], []);
            await Expect(f.C.StartRandomAsync(Id(), [f.Category.Id]));
            await Expect(f.C.OpenManualAsync(Id(), other.Id));
            await Expect(f.C.PreviousAsync(Id()));
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Pending!.ItemId == other.Id && f.C.View.Pending.Origin == VisitOrigin.Forward,
                "manual item outside selection restored by Forward");
            await Expect(f.C.NextAsync(Id()));
            Check(f.C.View.Pending!.Origin == VisitOrigin.Random && f.DrawCounts.SequenceEqual([3, 2]),
                "tail uses original random selection");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("random uniform item draw, fixed selection and exhaustion", async f =>
        {
            var selection = new HashSet<Guid> { f.Category.Id };
            await Expect(f.C.StartRandomAsync(Id(), selection));
            selection.Clear();
            Check(f.DrawCounts.Single() == 3 && f.C.View.Selected.Count == 1, "uniform index range and fixed selection");
            await Expect(f.C.NextAsync(Id())); await Expect(f.C.NextAsync(Id()));
            var before = f.C.View;
            await Expect(f.C.NextAsync(Id()), SessionStatus.NoCandidates);
            Check(f.C.View.Pending == before.Pending && f.C.View.Seen.Count == 3, "exhaustion retains visit");
            f.P.FailNext = true;
            f.Db.SaveSettings(new AppSettings(0));
            await Expect(f.C.StartRandomAsync(Id(), [f.Category.Id]), SessionStatus.Failed);
            Check(f.C.View.SessionId == before.SessionId && f.C.View.Pending == before.Pending, "failed restart keeps session");
            await Expect(f.C.StartRandomAsync(Id(), [f.Category.Id]));
            Check(f.C.View.SessionId != before.SessionId && f.C.View.Seen.Count == 1, "successful restart replaces session");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("Busy, duplicate command, cancelled late Ready and stale token", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            var before = f.C.View;
            var blocker = f.P.Block();
            var command = Id();
            var transition = f.C.OpenManualAsync(command, f.B.Id);
            await f.P.Entered.Task;
            Check(ReferenceEquals(transition, f.C.OpenManualAsync(command, f.B.Id)), "duplicate in-flight task");
            await Expect(f.C.NextAsync(Id()), SessionStatus.Busy);
            await Expect(f.C.SetSuppressedAsync(Id(), before.ActiveToken!, true), SessionStatus.Busy);
            var token = f.C.PreparingToken!;
            Check(!f.C.CancelOpening(token.SessionId, Id()), "wrong operation token");
            Check(f.C.CancelOpening(token.SessionId, token.OperationId), "cancel admitted");
            blocker.SetResult();
            await Expect(transition, SessionStatus.Cancelled);
            Check(f.C.View.Pending == before.Pending && f.P.Live == 1 && f.Db.GetHistory(f.A.Id).Count == 0, "late Ready disposed without commit");
            await Expect(f.C.OpenManualAsync(command, f.B.Id), SessionStatus.Cancelled);
            f.P.WrongToken = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.Cancelled);
            Check(f.C.View.Pending == before.Pending && f.P.Live == 1, "wrong Ready token disposed");
            f.P.FailNext = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.Failed);
            Check(f.C.View.Pending == before.Pending && f.C.View.Seen.Count == 1, "failed preparation preserves current");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("SQLite rollback, fixed payload retry, exact once", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            f.Sql("CREATE TRIGGER fail_visit BEFORE INSERT ON ViewHistory BEGIN SELECT RAISE(ABORT,'test'); END;");
            f.P.Last!.Position = PlaybackProgress.Video(77);
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.SaveFailed);
            var frozen = f.C.View.FrozenCommit!;
            Check(f.Db.CheckVisitCommit(frozen) == VisitCommitCheck.NotCommitted && f.Db.GetProgress(f.A.Id) is null, "rollback atomic");
            Check(f.P.Live == 1 && f.C.View.Pending!.ItemId == f.A.Id, "target released on failure");
            await Expect(f.C.NextAsync(Id()), SessionStatus.Busy);
            f.Now += 100;
            f.Sql("DROP TRIGGER fail_visit;");
            await Expect(f.C.RetryAsync(Id()));
            Check(f.Db.GetHistory(f.A.Id).Single().ViewedAtUtc == frozen.ViewedAtUtc, "retry time frozen");
            Check(f.Db.GetProgress(f.A.Id)!.Position.VideoPositionMs == 77, "retry position frozen");
            Check(f.Db.CommitVisit(frozen).Status == CommitStatus.AlreadyCommitted, "idempotent marker");
            Check(f.Db.CheckVisitCommit(frozen with { ViewedAtUtc = frozen.ViewedAtUtc + 1 }) == VisitCommitCheck.PayloadMismatch, "full payload confirmation");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("confirmed rollback resume recaptures, lost commit acknowledgement", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            f.FailCommit = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.SaveFailed);
            var frozen = f.C.View.FrozenCommit!;
            await Expect(f.C.ResumeAfterSaveFailureAsync(Id()));
            Check(f.P.LastActive!.Resumed, "playback state resumed");
            f.Now += 500;
            f.P.LastActive.Position = PlaybackProgress.Video(999);
            f.FailCommit = false; f.LoseAcknowledgement = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id));
            Check(f.Db.GetHistory(f.A.Id).Single().ViewedAtUtc != frozen.ViewedAtUtc, "new capture after confirmed rollback");
            Check(f.Db.GetProgress(f.A.Id)!.Position.VideoPositionMs == 999, "latest position recaptured");
            Check(f.Db.GetHistory(f.A.Id).Count == 1, "lost acknowledgement confirmed by marker");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("unavailable commit confirmation retains frozen visit", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            f.UnavailableDb = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.CommitUnknown);
            await Expect(f.C.ResumeAfterSaveFailureAsync(Id()), SessionStatus.CommitUnknown);
            await Expect(f.C.NextAsync(Id()), SessionStatus.Busy);
            Check(f.C.View.FrozenCommit is not null && f.C.View.Pending!.ItemId == f.A.Id, "unconfirmed visit retained");
            await f.P.LastActive!.DisposeAsync(); // Test fixture teardown, not a successful product leave.
        });
        await Scenario("four unsuppressed visits and 256-command cache", async f =>
        {
            var start = Id();
            await Expect(f.C.OpenManualAsync(start, f.A.Id));
            var initial = f.C.View.Pending;
            await Expect(f.C.OpenManualAsync(start, f.A.Id));
            Check(initial == f.C.View.Pending, "completed command not replayed");
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id));
            await Expect(f.C.PreviousAsync(Id()));
            await Expect(f.C.NextAsync(Id()));
            await Expect(f.C.LeaveAsync(Id()));
            Check(f.Db.GetHistory(f.A.Id).Concat(f.Db.GetHistory(f.B.Id)).Select(h => h.VisitId).Distinct().Count() == 4, "four durable visits");
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            var oldCommand = Id();
            await Expect(f.C.SetSuppressedAsync(oldCommand, f.C.View.ActiveToken!, true));
            for (int i = 0; i < 256; i++)
                await Expect(f.C.SetSuppressedAsync(Id(), f.C.View.ActiveToken!, false));
            await Expect(f.C.SetSuppressedAsync(oldCommand, f.C.View.ActiveToken!, true));
            Check(f.C.View.Pending!.SuppressHistory, "old command expired after 256 entries");
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("payload conflict blocks return and new visit", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            f.ConflictCommit = true;
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.CommitUnknown);
            await Expect(f.C.ResumeAfterSaveFailureAsync(Id()), SessionStatus.CommitUnknown);
            await Expect(f.C.OpenManualAsync(Id(), f.D.Id), SessionStatus.Busy);
            Check(f.C.View.Pending!.ItemId == f.A.Id && f.P.Live == 1, "conflict retains current");
            // Test-only remove the injected conflicting marker and history; never product recovery.
            f.Sql("DELETE FROM ViewHistory; DELETE FROM VisitCommit;");
            f.ConflictCommit = false;
            await Expect(f.C.RetryAsync(Id()));
            await Expect(f.C.LeaveAsync(Id()));
        });
        await Scenario("deletion failure/cancel, tombstone and isolated path", async f =>
        {
            await Expect(f.C.OpenManualAsync(Id(), f.A.Id));
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id));
            var visit = f.C.View.Pending;
            await Expect(f.C.ReportDeletionAsync(Id(), f.B.PathKey, DeletionOutcome.Unknown));
            await Expect(f.C.OpenManualAsync(Id(), f.D.Id), SessionStatus.CommitUnknown);
            Check(f.Db.GetHistory(f.B.Id).Count == 0, "unknown deletion cannot create history");
            await Expect(f.C.ReportDeletionAsync(Id(), f.B.PathKey, DeletionOutcome.Failed));
            await Expect(f.C.ReportDeletionAsync(Id(), f.B.PathKey, DeletionOutcome.Cancelled));
            Check(f.C.View.Pending == visit && f.Db.GetHistory(f.A.Id).Count == 1, "delete failure/cancel preserves history");
            await Expect(f.C.ReportDeletionAsync(Id(), f.B.PathKey, DeletionOutcome.Succeeded));
            Check(f.C.View.Pending is null && f.C.View.Cursor == 1 && f.C.View.Slots[1].Deleted && f.P.Live == 0, "deleted current no auto advance");
            await Expect(f.C.OpenManualAsync(Id(), f.B.Id), SessionStatus.Failed);
            await Expect(f.C.PreviousAsync(Id()));
            Check(f.C.View.Pending!.ItemId == f.A.Id, "back from tombstone");
            await Expect(f.C.ReportDeletionAsync(Id(), f.D.PathKey, DeletionOutcome.Unknown));
            await Expect(f.C.OpenManualAsync(Id(), f.D.Id), SessionStatus.Failed);
            await Expect(f.C.ReleaseDeletionQuarantineAsync(Id(), f.D.PathKey));
            await Expect(f.C.OpenManualAsync(Id(), f.D.Id));
            await Expect(f.C.LeaveAsync(Id()));
            Check(f.Db.GetHistory(f.B.Id).Count == 0, "deleted pending not committed");
        });
    }

    static async Task Scenario(string name, Func<Fixture, Task> test)
    {
        using var f = new Fixture();
        await test(f);
        Check(f.P.MaxLive <= 2, "maximum current + prepared ownership");
        Console.WriteLine("PASS: T06 " + name);
    }

    sealed class Fixture : IDisposable
    {
        public string DirectoryPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rmm-t06-" + Id());
        public LibraryDatabase Db;
        public SessionCoordinator C;
        public FakePreparer P = new();
        public Category Category = new(Id(), "Videos", MediaType.Video);
        public CategorySource Source;
        public MediaItem A, B, D;
        public long Now = 2000000000000;
        public List<int> DrawCounts = [];
        public bool FailCommit, LoseAcknowledgement, ConflictCommit, UnavailableDb;
        public Fixture()
        {
            Db = LibraryDatabase.Open(System.IO.Path.Combine(DirectoryPath, "library.db"));
            Db.SaveCategory(Category);
            Source = Db.AddSource(new(Id(), Category.Id, @"C:\Media", @"C:\MEDIA"));
            MediaItem Item(string name) => new(Id(), Category.Id, MediaType.Video,
                @"C:\Media\" + name + ".mp4", @"C:\MEDIA\" + name.ToUpperInvariant() + ".MP4", 1, 0);
            A = Item("a"); B = Item("b"); D = Item("d");
            Db.ApplyObservedItems([A, B, D], []);
            C = new(Db, P, () => Now, n => { DrawCounts.Add(n); return 0; }, request =>
            {
                Check(P.LastActive?.Paused == true, "pause/capture precedes commit");
                Check(P.Last == P.LastActive || P.Last?.Activated == false, "prepared target is hidden until commit");
                if (UnavailableDb) { Db.Dispose(); throw new Exception("database disconnected"); }
                if (FailCommit) return new(CommitStatus.Failed);
                if (ConflictCommit) { Db.CommitVisit(request with { ViewedAtUtc = request.ViewedAtUtc + 1 }); throw new Exception("conflict"); }
                var result = Db.CommitVisit(request);
                if (LoseAcknowledgement) throw new Exception("lost acknowledgement");
                return result;
            });
        }
        public void Sql(string sql)
        {
            using var connection = new SqliteConnection($"Data Source={System.IO.Path.Combine(DirectoryPath, "library.db")};Pooling=False");
            connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; command.ExecuteNonQuery();
        }
        public void Dispose() { Db.Dispose(); System.IO.Directory.Delete(DirectoryPath, true); }
    }
    sealed class FakePreparer : ISessionMediaPreparer
    {
        public bool FailNext, WrongToken;
        public int Live, MaxLive;
        public FakeMedia? Last, LastActive;
        TaskCompletionSource? blocked;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Block()
        {
            Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        public async Task<SessionPreparation> PrepareAsync(MediaItem item, PlaybackProgress? progress, SessionToken token, CancellationToken cancel)
        {
            if (FailNext) { FailNext = false; return new(PreparationStatus.Failed, token); }
            Last = new FakeMedia(this, token, progress ?? (item.MediaType == MediaType.Comic
                ? PlaybackProgress.Comic(0) : PlaybackProgress.Video(0)));
            var media = Last;
            Live++; MaxLive = Math.Max(MaxLive, Live);
            var wait = blocked; blocked = null;
            Entered.TrySetResult();
            if (wait is not null) await wait.Task; // Deliberately ignore cancellation to model late native completion.
            if (WrongToken) { WrongToken = false; return new(PreparationStatus.Ready, token with { OperationId = Id() }, media); }
            return new(PreparationStatus.Ready, token, media);
        }
    }
    sealed class FakeMedia(FakePreparer owner, SessionToken prepared, PlaybackProgress position) : ISessionMedia
    {
        public PlaybackProgress Position = position;
        public bool Resumed, Paused, Activated;
        private SessionToken? active;
        private bool disposed;
        public PlaybackProgress PauseAndCapture(SessionToken token)
        { Check(token == active && !disposed, "capture current token"); Paused = true; return Position; }
        public void Resume(SessionToken token) { Check(token == active && !disposed, "resume current token"); Resumed = true; Paused = false; }
        public void Activate(SessionToken token)
        { Check(token with { VisitId = null } == prepared && !disposed, "activate prepared token"); active = token; Activated = true; owner.LastActive = this; }
        public ValueTask DisposeAsync() { if (!disposed) { disposed = true; owner.Live--; } return ValueTask.CompletedTask; }
    }
}
