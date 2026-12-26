using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RandomMultimediaManager.App;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Deletion;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.App.Video;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.App.Viewing;
using RandomMultimediaManager.App.Views;
using RandomMultimediaManager.Core;
using SkiaSharp;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var app = new VerificationApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var surface = new Grid();
        var window = new Window { Content = surface, Width = 900, Height = 650 };
        window.Loaded += async (_, _) =>
        {
            int code = 0;
            try
            {
                if (args is [] or ["--updates"])
                {
                    await GitHubUpdateVerification.Run();
                    await UpdateWindowVerification.Run();
                }
                if (args is ["--updates"]) return;
                if (args is [] or ["--subtitles"]) await VerifySubtitles();
                if (args is ["--subtitles"]) return;
                if (args is [] or ["--folders"]) await FolderWorkflowVerification.Run();
                if (args is ["--folders"]) return;
                bool b1 = args is ["--b1"];
                if (!b1) await Verify(surface, false, w1: true);
                if (args is ["--w1"]) return;
                if (args is ["--w3"])
                {
                    await T13ViewingShortcutsVerification.Run();
                    return;
                }
                if (args is ["--w2"])
                {
                    await T17LibraryBrowserVerification.Run();
                    return;
                }
                await Verify(surface, b1);
                if (b1) return;
                await T12NativeVerification.Run(surface);
                await T15NativeVerification.Run();
                await T16VideoVerification.Run(surface);
                await T17LibraryBrowserVerification.Run();
                await T13ViewingShortcutsVerification.Run();
                await T18A2NativeVerification.Run();
                await T18A4NativeVerification.Run();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            finally
            {
                await PreparedVideo.ShutdownRuntimeAsync();
                window.Close();
                app.Shutdown(code);
            }
        };
        return app.Run(window);
    }
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); Console.WriteLine("PASS " + message); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject node)
            { yield return node; foreach (var descendant in Descendants(node)) yield return descendant; }
    }
    private static async Task Wait(Func<bool> condition)
    {
        var deadline=DateTime.UtcNow.AddSeconds(45);
        while(!condition()) { if(DateTime.UtcNow>deadline) throw new TimeoutException("UI condition"); await Task.Delay(50); }
    }
    private static async Task VerifySubtitles()
    {
        string root = Directory.CreateTempSubdirectory("rmm-subtitles-").FullName;
        try
        {
            string path = Path.Combine(root, "video.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "silent.mp4"), path);
            await File.WriteAllTextAsync(Path.ChangeExtension(path, ".ko.srt"),
                "1\n00:00:00,500 --> 00:00:04,000\n한글 자막\n\n2\n00:00:04,500 --> 00:00:05,900\n다음 자막\n");
            using var db = LibraryDatabase.Open(Path.Combine(root, "library.db"));
            var category = new Category(Guid.NewGuid(), "Video", MediaType.Video);
            db.SaveCategory(category);
            db.AddSource(new CategorySource(Guid.NewGuid(), category.Id, root, root.ToUpperInvariant()));
            bool rejectAccess = false;
            var access = new ViewingAccess(db,
                observe: (path, _) => Task.FromResult(StorageObservation.Classify(path, MappingLookup.NotMapped,
                    localDriveType: true, device: "test-device", volume: "test-volume")),
                accessible: (_, _) => rejectAccess ? Task.FromException(new IOException("temporary denial")) : Task.CompletedTask);
            var file = new FileInfo(path);
            var item = new MediaItem(Guid.NewGuid(), category.Id, category.MediaType, path, path.ToUpperInvariant(),
                file.Length, file.LastWriteTimeUtc.Ticks);
            db.ApplyObservedItems([item], []);
            var window = new ViewingWindow(db, initialManualItemId: item.Id, access: access) { ShowActivated = false };
            try
            {
                window.Show();
                var controls = (FrameworkElement)window.FindName("VideoControls");
                var files = (ComboBox)window.FindName("ExternalSubtitles");
                var tracks = (ComboBox)window.FindName("SubtitleTracks");
                var status = (TextBlock)window.FindName("Status");
                await Wait(() => window.Current?.Video is not null && controls.IsEnabled);
                var video = window.Current!.Video!;
                var visit = window.Current.VideoVisit;
                int id = video.SelectedSubtitleTrack(visit);
                Check(id >= 0 && files.Items.Count == 1, "one automatic external subtitle");
                video.SetMuted(visit, true);
                Check(await video.SeekAsync(visit, 1500), "seek into a subtitle");
                await Wait(() => video.CaptureProgress(visit).VideoPositionMs is >= 1750 and < 3500);
                video.SetPaused(visit, true);
                await Wait(() => video.Snapshot(visit).State == LibVLCSharp.Shared.VLCState.Paused);
                Check(video.SetRate(visit, .5f), "paused speed change");
                var player = (LibVLCSharp.Shared.MediaPlayer)typeof(PreparedVideo)
                    .GetField("player", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(video)!;
                async Task<bool> WaitForCaption(bool expected)
                {
                    // silent.mp4 has a solid blue background. Inspect native frames, not just the active track.
                    for (int i = 0; i < 8; i++)
                    {
                        await Task.Delay(100);
                        string png = Path.Combine(root, Guid.NewGuid() + ".png");
                        if (!player.TakeSnapshot(0, png, 0, 0)) throw new Exception("native subtitle snapshot failed");
                        if (!File.Exists(png)) continue;
                        using var image = SKBitmap.Decode(png) ?? throw new Exception("subtitle snapshot could not be decoded");
                        bool visible = image.Pixels.Skip(image.Width * image.Height / 2).Any(p => p.Red > 150 && p.Green > 150);
                        if (visible == expected) return true;
                    }
                    return false;
                }
                Check(await WaitForCaption(true), "paused fixture shows initial cue");
                long? position = video.CaptureProgress(visit).VideoPositionMs;
                bool cleared = true, selected = true, restored = true;
                for (int i = 0; i < 3; i++)
                {
                    await ClickOnAndWait(window, "자막 끄기", () => controls.IsEnabled);
                    Check(video.SelectedSubtitleTrack(visit) < 0 && await WaitForCaption(false), "subtitle off removes cue");
                    cleared &= files.SelectedIndex == -1 && status.Text == "자막을 껐습니다.";
                    if (i == 1)
                    {
                        rejectAccess = true;
                        files.SelectedIndex = 0;
                        await Wait(() => controls.IsEnabled);
                        rejectAccess = false;
                        Check(files.SelectedIndex < 0 && video.SelectedSubtitleTrack(visit) < 0,
                            "access failure rolls back the selection so the same file can be retried");
                    }
                    if (i < 2) files.SelectedIndex = 0;
                    else tracks.SelectedItem = video.SubtitleTracks(visit).Single(t => t.Id == id);
                    await Wait(() => controls.IsEnabled);
                    selected &= video.SelectedSubtitleTrack(visit) == id && files.SelectedIndex == 0
                        && tracks.SelectedItem is LibVLCSharp.Shared.Structures.TrackDescription track
                        && track.Id == id && status.Text.Contains("video.ko.srt");
                    restored &= await WaitForCaption(true);
                    var after = video.Snapshot(visit);
                    Check(after.State == LibVLCSharp.Shared.VLCState.Paused && after.Progress.VideoPositionMs == position
                        && after.Muted && after.Rate == .5f && after.Visit == visit && db.GetHistory(item.Id).Count == 0,
                        "subtitle changes preserve pause, position, mute, speed and visit");
                }
                Check(cleared && selected && restored,
                    $"subtitle off clears selection and status={cleared}, same file or track reselects={selected}, current cue returns={restored}");
            }
            finally { await window.RequestCloseAsync(); }
            Check(db.GetHistory(item.Id).Count == 1, "subtitle test saves one visit on close");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task Verify(Grid surface, bool b1, bool w1 = false)
    {
        string root = Path.Combine(Path.GetTempPath(), "rmm-t11-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        bool failed = false;
        try
        {
            string comicPath = Path.Combine(root,"comic.cbz");
            using (var zip = ZipFile.Open(comicPath,ZipArchiveMode.Create))
            using (var bitmap = new SKBitmap(80,100))
            {
                bitmap.Erase(SKColors.Navy);
                using var image = SKImage.FromBitmap(bitmap);
                using var png = image.Encode(SKEncodedImageFormat.Png,100);
                for (int i=0;i<3;i++) { using var stream=zip.CreateEntry($"{i}.png").Open(); png.SaveTo(stream); }
            }
            string videoPath=Path.Combine(root,"silent.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"silent.mp4"),videoPath);
            using var db=LibraryDatabase.Open(Path.Combine(root,"library.db"));
            if (w1)
            {
                var service = new DeletionService(db, new DeletionJournal(Path.Combine(root, "empty-journal")),
                    _ => throw new InvalidOperationException("Unexpected deletion"));
                await service.InitializeAsync();
                var emptyMain = new MainWindow(db, service);
                try
                {
                    emptyMain.Show();
                    var emptyBrowser = (LibraryBrowserView)emptyMain.FindName("LibraryBrowser");
                    await Wait(() => ((LibraryBrowserViewModel)emptyBrowser.DataContext).StatusMessage.Contains("등록된 분류"));
                    Check(((TextBlock)emptyBrowser.FindName("FirstSteps")).IsVisible &&
                        !((Button)emptyMain.FindName("RandomStart")).IsEnabled && ((Button)emptyMain.FindName("Manage")).IsVisible,
                        "W2 empty library explains setup and disables random start");
                }
                finally { await emptyMain.StopScanningAsync(); emptyMain.Close(); }
            }
            var comicCategory=new Category(Guid.NewGuid(),"Comic",MediaType.Comic);
            var videoCategory=new Category(Guid.NewGuid(),"Video",MediaType.Video);
            foreach(var category in new[]{comicCategory,videoCategory})
            {
                db.SaveCategory(category);
                db.AddSource(new(Guid.NewGuid(),category.Id,root,root.ToUpperInvariant()));
            }
            MediaItem Item(Category category,string path)
            {
                var file=new FileInfo(path);
                return new(Guid.NewGuid(),category.Id,category.MediaType,path,path.ToUpperInvariant(),file.Length,file.LastWriteTimeUtc.Ticks);
            }
            var comic=Item(comicCategory,comicPath); var video=Item(videoCategory,videoPath);
            db.ApplyObservedItems([comic,video],[]);
            if (w1)
            {
                await VerifyStart(db, root, comic, video);
                return;
            }
            db.SaveProgress(comic.Id,PlaybackProgress.Comic(2,.3),1);
            ViewingMedia? current=null;
            var content=new ContentControl(); surface.Children.Add(content);
            var videoSurface=new Grid(); surface.Children.Insert(0,videoSurface);
            var preparer=new ViewingMediaPreparer(videoSurface,m=>{current=m;content.Content=m.ComicContent;},m=>{if(ReferenceEquals(current,m)){current=null;content.Content=null;}});
            bool fail=false;
            var session=new SessionCoordinator(db,preparer,commitVisit:r=>fail?new(CommitStatus.Failed):db.CommitVisit(r));
            Check((await session.StartRandomAsync(Guid.NewGuid(),[comicCategory.Id])).Status==SessionStatus.Completed,"actual comic adapter starts random");
            var first=session.View.ActiveToken!;
            Check(current!.Capture(first)==PlaybackProgress.Comic(2,.3),"comic resume page and offset");
            Check(!session.ObserveProgress(first with{VisitId=Guid.NewGuid()},PlaybackProgress.Comic(0)),"late visit observation rejected");
            await session.SetSuppressedAsync(Guid.NewGuid(),first,true);
            Check((await session.OpenManualAsync(Guid.NewGuid(),video.Id)).Status==SessionStatus.Completed,"comic to actual video");
            Check(db.GetHistory(comic.Id).Count==0 && db.GetProgress(comic.Id)!.Position.ComicPageIndex==2,"suppressed visit saves progress only");
            var videoToken=session.View.ActiveToken!;
            Check(current!.Video!.Operation.SessionId==videoToken.SessionId && current.VideoVisit.VisitId==videoToken.VisitId,"video operation and visit mapping");
            current.Video.SetPaused(current.VideoVisit,true);
            await Wait(() => current.Video.Snapshot(current.VideoVisit).State == LibVLCSharp.Shared.VLCState.Paused);
            var prior=current.Video.Snapshot(current.VideoVisit);
            var absent=video with{Id=Guid.NewGuid(),Path=Path.Combine(root,"absent.mp4"),PathKey=Path.Combine(root,"absent.mp4").ToUpperInvariant()};
            db.ApplyObservedItems([absent],[]);
            Check((await session.OpenManualAsync(Guid.NewGuid(),absent.Id)).Status==SessionStatus.Failed && session.View.ActiveToken==videoToken,"failed video preparation preserves active visit");
            Check(current.Video.Snapshot(current.VideoVisit).State==prior.State,"failed preparation preserves pause");
            fail=true;
            Check((await session.PreviousAsync(Guid.NewGuid())).Status==SessionStatus.SaveFailed,"actual adapters preserve frozen save failure");
            var frozen=session.View.FrozenCommit;
            Check(frozen is not null && session.View.ActiveToken==videoToken,"frozen payload and video remain owned");
            Check((await session.ResumeAfterSaveFailureAsync(Guid.NewGuid())).Status==SessionStatus.Completed,"confirmed rollback resumes current");
            Check(current.Video.Snapshot(current.VideoVisit).State==prior.State,"rollback restores paused state");
            fail=false;
            Check((await session.PreviousAsync(Guid.NewGuid())).Status==SessionStatus.Completed,"video to back comic");
            Check(session.View.ActiveToken!.VisitId!=first.VisitId && session.View.Pending!.SuppressHistory==false,"back creates unsuppressed visit");
            db.SetFavorite(comic.Id,true); db.SetRandomExcluded(comic.Id,true);
            Check((await session.NextAsync(Guid.NewGuid())).Status==SessionStatus.Completed,"forward reopens video");
            Check(db.GetHistory(comic.Id).Count==1,"back visit records independently from first suppression");
            Check((await session.PreviousAsync(Guid.NewGuid())).Status==SessionStatus.Completed,"permanent exclusion does not remove back slot");
            await session.SetSuppressedAsync(Guid.NewGuid(),session.View.ActiveToken!,true);
            Check((await session.LeaveAsync(Guid.NewGuid())).Status==SessionStatus.Completed,"normal leave commits and releases");
            Check(current is null && session.View.SessionId is null && videoSurface.Children.Count==0,"no current or prepared media remains");
            Check(db.GetHistory(comic.Id).Count==1 && db.GetItems(comicCategory.Id).Single().IsFavorite,"past history and favorite retained");
            using(var locked=File.Open(comicPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
            using(var locked=File.Open(videoPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){}
            Check(true,"comic and video handles released");
            using var cancelled=new CancellationTokenSource(); cancelled.Cancel();
            var cancelResult=await preparer.PrepareAsync(comic,null,new(Guid.NewGuid(),Guid.NewGuid(),comic.Id),cancelled.Token);
            Check(cancelResult.Status==PreparationStatus.Cancelled,"actual adapter cancellation");
            db.SetRandomExcluded(comic.Id,false);
            db.SaveSettings(new(0));
            db.ApplyObservedItems([], [absent.Id]);
            var ui = new ViewingWindow(db);
            ui.Show();
            await Wait(() => ((ListBox)ui.FindName("Categories")).Items.Count == 2
                && ((FrameworkElement)ui.FindName("SessionControls")).IsEnabled);
            var categories = (ListBox)ui.FindName("Categories");
            categories.SelectAll();
            void Click(string label) => Descendants(ui).OfType<Button>().Single(b => Equals(b.Content,label))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("랜덤 시작");
            await Wait(() => ui.Current is not null && ((FrameworkElement)ui.FindName("SessionControls")).IsEnabled);
            var uiFirst=ui.Coordinator.View.ActiveToken!;
            Check(ui.Coordinator.View.Selected.Count==2,"actual UI multi-category selection");
            await Task.Delay(5500);
            await Wait(() => ((FrameworkElement)ui.FindName("SessionControls")).IsEnabled);
            Check(db.GetProgress(uiFirst.ItemId) is not null,"UI five-second progress checkpoint");
            Click("다음 파일");
            await Wait(() => ui.Coordinator.View.ActiveToken != uiFirst && ((FrameworkElement)ui.FindName("SessionControls")).IsEnabled);
            Check(ui.Current!.Item.Id!=uiFirst.ItemId,"UI mixed media next");
            Click("이전 파일");
            await Wait(() => ui.Coordinator.View.ActiveToken?.ItemId==uiFirst.ItemId && ((FrameworkElement)ui.FindName("SessionControls")).IsEnabled);
            Check(ui.Coordinator.View.ActiveToken!.VisitId!=uiFirst.VisitId,"UI back creates new visit");
            bool closed=false; ui.Closed+=(_,_)=>closed=true;
            ui.Close();
            await Wait(()=>closed);
            Check(ui.Coordinator.View.SessionId is null,"actual UI normal close finishes LeaveAsync");
            db.AddSource(new(Guid.NewGuid(), comicCategory.Id, root, root.ToUpperInvariant(), true, false));
            db.SetRandomExcluded(comic.Id, true);
            db.SaveCategory(comicCategory with { IsEnabled = false });
            var manual = new ViewingWindow(db, null, comic.Id);
            manual.Show();
            await Wait(() => manual.Current?.Item.Id == comic.Id
                && ((FrameworkElement)manual.FindName("SessionControls")).IsEnabled);
            var manualVisit = manual.Coordinator.View.Pending!;
            Check(manualVisit.Origin == VisitOrigin.Manual
                && db.GetHistory(comic.Id).All(history => history.VisitId != manualVisit.VisitId),
                "T17 manual open permits recently viewed, random-excluded items in inactive categories");
            bool manualClosed = false; manual.Closed += (_, _) => manualClosed = true;
            manual.Close();
            await Wait(() => manualClosed);
            Check(db.GetHistory(comic.Id).Any(history => history.VisitId == manualVisit.VisitId
                && history.Origin == VisitOrigin.Manual),
                "T17 manual viewing uses the existing normal leave and history commit");
            db.SaveCategory(comicCategory with { IsEnabled = true });
            db.SetRandomExcluded(comic.Id, false);
            string secondVideoPath = Path.Combine(root, "전방 항목.mp4");
            File.Copy(videoPath, secondVideoPath);
            var secondVideoFile = new FileInfo(secondVideoPath);
            var secondVideo = new MediaItem(Guid.NewGuid(), videoCategory.Id, MediaType.Video,
                secondVideoFile.FullName, secondVideoFile.FullName.ToUpperInvariant(), secondVideoFile.Length,
                secondVideoFile.LastWriteTimeUtc.Ticks);
            db.ApplyObservedItems([secondVideo], []);
            Check(db.GetItems(videoCategory.Id).Where(item => !item.IsMissing && !item.IsRandomExcluded)
                .Select(item => item.Id).ToHashSet().SetEquals(new[] { video.Id, secondVideo.Id }),
                "T17 random fixture contains exactly two real videos, excluding the earlier absent failure fixture");
            var browserSession = new ViewingWindow(db);
            browserSession.Show();
            await Wait(() => ((ListBox)browserSession.FindName("Categories")).Items.Count == 2
                && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            var videoCategoryPicker = (ListBox)browserSession.FindName("Categories");
            videoCategoryPicker.SelectedItem = videoCategoryPicker.Items.Cast<Category>()
                .Single(value => value.Id == videoCategory.Id);
            ClickOn(browserSession, "랜덤 시작");
            await Wait(() => browserSession.Current is not null
                && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            await ClickOnAndWait(browserSession, "다음 파일",
                () => browserSession.Coordinator.View.Slots.Count == 2
                    && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            Guid forwardItemId = browserSession.Coordinator.View.Slots[1].ItemId;
            await ClickOnAndWait(browserSession, "이전 파일",
                () => browserSession.Coordinator.View.Cursor == 0
                    && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            Guid priorItemId = browserSession.Coordinator.View.ActiveToken!.ItemId;
            await SelectFromLibraryAsync(browserSession, comicCategory, comic);
            await Wait(() => browserSession.Current?.Item.Id == comic.Id
                && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            Check(browserSession.Coordinator.View.Cursor == 1
                && browserSession.Coordinator.View.Slots.Count == 3
                && browserSession.Coordinator.View.Slots[0].ItemId == priorItemId
                && browserSession.Coordinator.View.Slots[1].ItemId == comic.Id
                && browserSession.Coordinator.View.Slots[2].ItemId == forwardItemId,
                "T17 manual library open inserts after the cursor and preserves Forward history");
            // The focused run fixes the six-second fixture at its last millisecond.
            // The full suite still exercises the position actually saved by the previous visit.
            if (b1)
                db.SaveProgress(forwardItemId, PlaybackProgress.Video(5999), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var savedMs = db.GetProgress(forwardItemId)?.Position.VideoPositionMs;
            Console.WriteLine($"T17 Forward target={forwardItemId} savedMs={savedMs} from={browserSession.Current!.Item.Id}");
            try
            {
                await ClickOnAndWait(browserSession, "다음 파일",
                    () => ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
                Check(browserSession.Current?.Item.Id == forwardItemId, "T17 Forward opened the retained video");
            }
            catch
            {
                var status = ((TextBlock)browserSession.FindName("Status")).Text;
                Console.Error.WriteLine($"T17 Forward current={browserSession.Current?.Item.Id} cursor={browserSession.Coordinator.View.Cursor} status={status}");
                try
                {
                    if (!await browserSession.RequestCloseAsync())
                        Console.Error.WriteLine($"T17 close failed: {browserSession.CloseError}");
                }
                catch (Exception close) { Console.Error.WriteLine($"T17 close failed: {close}"); }
                throw;
            }
            var beforeNoOp = browserSession.Current;
            var tokenBeforeNoOp = browserSession.Coordinator.View.ActiveToken;
            await SelectFromLibraryAsync(browserSession, videoCategory,
                secondVideo.Id == forwardItemId ? secondVideo : video);
            await Wait(() => ReferenceEquals(browserSession.Current, beforeNoOp)
                && browserSession.Coordinator.View.ActiveToken == tokenBeforeNoOp
                && ((FrameworkElement)browserSession.FindName("SessionControls")).IsEnabled);
            Check(ReferenceEquals(browserSession.Current, beforeNoOp)
                && browserSession.Coordinator.View.ActiveToken == tokenBeforeNoOp
                && ((TextBlock)browserSession.FindName("Status")).Text == "이미 감상 중인 파일입니다.",
                "T17 selecting the current ItemId is a no-op in the active viewing session");
            var beforeBrowserExit = browserSession.Current;
            var tokenBeforeBrowserExit = browserSession.Coordinator.View.ActiveToken;
            await RequestExitWithLibraryOpenAsync(browserSession);
            Check(ReferenceEquals(browserSession.Current, beforeBrowserExit)
                && browserSession.Coordinator.View.ActiveToken == tokenBeforeBrowserExit,
                "T17 exit request closes the library modal without changing the active visit");
            bool browserSessionClosed = false;
            browserSession.Closed += (_, _) => browserSessionClosed = true;
            browserSession.Close();
            await Wait(() => browserSessionClosed);
            using (var archive = File.Open(comicPath, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(archive.Length > 0, "T17 comic handle released after closing the viewing window");
            // No current visit means LeaveAsync completes synchronously; Close must still run
            // after the original Closing event has unwound (one X, including NoCandidates).
            foreach (bool noCandidates in new[] { false, true })
            {
                var empty = new ViewingWindow(db);
                empty.Show();
                await Wait(() => ((ListBox)empty.FindName("Categories")).Items.Count == 2
                    && ((FrameworkElement)empty.FindName("SessionControls")).IsEnabled);
                if (noCandidates)
                {
                    db.SetRandomExcluded(comic.Id,true);
                    var choices=(ListBox)empty.FindName("Categories");
                    choices.SelectedItem=choices.Items.Cast<Category>().Single(c=>c.Id==comicCategory.Id);
                    Descendants(empty).OfType<Button>().Single(b=>Equals(b.Content,"랜덤 시작"))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Wait(()=>((TextBlock)empty.FindName("Status")).Text.Contains("후보가 없습니다"));
                    await Wait(()=>((FrameworkElement)empty.FindName("SessionControls")).IsEnabled);
                }
                bool emptyClosed=false; empty.Closed+=(_,_)=>emptyClosed=true;
                empty.Close();
                await Wait(()=>emptyClosed);
                Check(true,noCandidates ? "one close after no candidates" : "one close before viewing");
            }

        }
        catch { failed = true; throw; }
        finally
        {
            try { Directory.Delete(root, true); }
            catch (Exception cleanup) when (failed) { Console.Error.WriteLine($"Additional cleanup failure: {cleanup}"); }
        }
    }
    private static async Task VerifyStart(LibraryDatabase db, string root, MediaItem comic, MediaItem video)
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scans = new ScanCoordinator(db, collect: async (_, _, _, _, _) =>
        {
            entered.TrySetResult();
            await release.Task;
            return new([], [], []);
        });
        var deletions = new DeletionService(db, new DeletionJournal(Path.Combine(root, "journal")),
            _ => throw new InvalidOperationException("Unexpected deletion"));
        await deletions.InitializeAsync();
        var main = new MainWindow(db, deletions, scans);
        var picker = (ListBox)main.FindName("RandomCategories");
        var start = (Button)main.FindName("RandomStart");
        var browser = (LibraryBrowserView)main.FindName("LibraryBrowser");
        var library = (LibraryBrowserViewModel)browser.DataContext;
        T RowControl<T>(Category category) where T : FrameworkElement
        {
            var container = (ListBoxItem)picker.ItemContainerGenerator.ContainerFromItem(category);
            var presenter = (ContentPresenter)System.Windows.Media.VisualTreeHelper.GetChild(container, 0);
            var row = (DockPanel)System.Windows.Media.VisualTreeHelper.GetChild(presenter, 0);
            return row.Children.OfType<T>().Single();
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static bool Ready(ViewingWindow view) => ((FrameworkElement)view.FindName("SessionControls")).IsEnabled;
        static string Status(ViewingWindow view) => ((TextBlock)view.FindName("Status")).Text;
        try
        {
            main.Show();
            await Wait(() => library.VisibleItems.Any(row => row.Item.Id == comic.Id));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            _ = main.Dispatcher.BeginInvoke(new Action(() => Click((Button)main.FindName("ViewingSettings"))));
            await Wait(() => main.Viewing is { } settings && Ready(settings) && Status(settings).Length != 0);
            var options = main.Viewing!;
            var days = (TextBox)options.FindName("Days");
            var saveOptions = (Button)options.FindName("SaveOptions");
            Check(options.Owner is null && main.LibraryPane.IsEnabled && days.IsVisible &&
                options.Current is null && options.Coordinator.View.Pending is null,
                "W3 settings open independently before playback with no visit");
            options.Width = options.MinWidth;
            options.Height = options.MinHeight;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(saveOptions.TranslatePoint(new Point(saveOptions.ActualWidth, 0), options).X <= options.ActualWidth &&
                !((Button)options.FindName("RetryButton")).IsVisible && !((Button)options.FindName("CancelButton")).IsVisible,
                "W3 minimum width fits settings with idle recovery actions hidden");
            var original = db.GetSettings();
            days.Text = "-1";
            Click(saveOptions);
            await Wait(() => Ready(options));
            Check(db.GetSettings() == original && days.Text == original.HistoryExclusionDays.ToString(),
                "W3 invalid settings preserve the previous value");
            days.Text = "12";
            Click(saveOptions);
            await Wait(() => Ready(options));
            Check(db.GetSettings().HistoryExclusionDays == 12 && options.Coordinator.View.Pending is null,
                "W3 existing settings persist without starting a session");
            ClickOn(options, "‹ 목록으로 돌아가기");
            await Wait(() => main.Viewing is null);
            db.SaveSettings(original);
            var comicCategory = picker.Items.Cast<Category>().Single(c => c.Id == comic.CategoryId);
            var videoCategory = picker.Items.Cast<Category>().Single(c => c.Id == video.CategoryId);
            Click(RowControl<Button>(videoCategory));
            await Wait(() => library.VisibleItems.Any(row => row.Item.Id == video.Id));
            Check(!start.IsEnabled && picker.SelectedItems.Count == 0, "W1 browsing does not select random categories");
            var comicCheck = RowControl<CheckBox>(comicCategory);
            Check(comicCheck.Focus() && RowControl<Button>(comicCategory).Focus(), "W2 check and browse are separate keyboard targets");
            comicCheck.IsChecked = true;
            RowControl<CheckBox>(videoCategory).IsChecked = true;
            Check(start.IsEnabled && library.SelectedCategory == videoCategory, "W1 multi-selection preserves browsing");
            var search = (TextBox)browser.FindName("Search");
            search.Text = "no-match";
            Check(library.VisibleItems.Count == 0 && library.StatusMessage.Contains("검색") &&
                ((TextBlock)main.FindName("PickedCount")).Text.Contains("2개"), "W2 search empty state preserves both checks");
            search.Text = "";
            library.SelectedFavoriteFilter = library.FavoriteFilters.Single(f => f.Value == true);
            Check(library.VisibleItems.Count == 0 && picker.SelectedItems.Count == 2, "W2 filters do not change random targets");
            library.SelectedFavoriteFilter = library.FavoriteFilters[0];
            Click((Button)browser.FindName("ManageFolders"));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var editor = (CategoryEditorView)main.FindName("CategoryEditor");
            var scroll = (ScrollViewer)editor.FindName("EditorScroll");
            var save = (Button)editor.FindName("SaveSource");
            var scanButton = (Button)editor.FindName("Scan");
            Check(((CategoryEditorViewModel)editor.DataContext).SelectedCategory?.Id == video.CategoryId &&
                save.TranslatePoint(new Point(0, save.ActualHeight), scroll).Y <= scroll.ActualHeight &&
                scanButton.IsVisible && scanButton.Focus(), "W2 960x640 folder management exposes save and scan");
            main.Width = main.MinWidth;
            main.Height = main.MinHeight;
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            scroll.ScrollToEnd();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var policy = (Button)editor.FindName("SavePolicy");
            Check(scroll.ScrollableHeight > 0 && policy.TranslatePoint(new Point(0, policy.ActualHeight), scroll).Y <= scroll.ActualHeight + 1 &&
                scanButton.TranslatePoint(new Point(0, scanButton.ActualHeight), main).Y <= main.ActualHeight,
                "W2 minimum window scrolls to refresh policy while scan stays visible");
            Click((Button)main.FindName("BackToLibrary"));
            await Wait(() => browser.IsVisible);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(picker.SelectedItems.Count == 2 && library.SelectedCategory?.Id == video.CategoryId &&
                ((Button)main.FindName("Recovery")).IsVisible && search.IsKeyboardFocused,
                "W2 return restores valid checks, browsing, search focus and recovery access");
            // Make the first draw deterministic without changing the two selected categories.
            db.SetRandomExcluded(video.Id, true);
            var scan = scans.ScanCategoryAsync(comic.CategoryId);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Click(start);
            picker.SelectedItems.Remove(comicCategory);
            Click(start);
            Check(main.Viewing is null, "W1 waits for outstanding scan IO");
            var scanWait = (TextBlock)main.FindName("ScanWait");
            Check(scanWait.IsVisible, "W2 shows the wait message during a scan");
            release.SetResult();
            await scan;
            await Wait(() => main.Viewing is { } v && v.Current is not null && Ready(v));
            var view = main.Viewing!;
            var panel = (System.Windows.Controls.Primitives.ToggleButton)view.FindName("Options");
            Check(((TextBlock)view.FindName("FileTitle")).Text == Path.GetFileName(comic.Path)
                && panel.IsChecked == false && ((CheckBox)view.FindName("Suppressed")).IsVisible &&
                !((CheckBox)view.FindName("Excluded")).IsVisible, "W3 file header separates visit suppression from permanent exclusion");
            panel.IsChecked = true;
            Check(((CheckBox)view.FindName("Excluded")).IsVisible && ((TextBox)view.FindName("Days")).IsVisible,
                "W3 settings and permanent exclusion are accessible during playback");
            panel.IsChecked = false;
            var pending = view.Coordinator.View.Pending;
            Check(pending?.Origin == VisitOrigin.Random && pending.ItemId == comic.Id &&
                view.Coordinator.View.Selected.SetEquals([comic.CategoryId, video.CategoryId]) &&
                ((ListBox)view.FindName("Categories")).SelectedItems.Count == 2,
                "W1 uses the click-time snapshot and mirrors both categories");
            view.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(main.Viewing == view && view.Coordinator.View.Pending == pending && db.GetHistory(comic.Id).Count == 0,
                "W1 duplicate click and Loaded do not replace Pending");
            Check((await scans.ScanCategoryAsync(comic.CategoryId)).Status == LibraryScanStatus.Cancelled,
                "W1 independent player retains scan exclusion");
            await view.RequestCloseAsync();
            await Wait(() => main.Viewing is null);
            Check(!scanWait.IsVisible, "W2 clears the wait message after viewing");
            Check(db.GetHistory(comic.Id).Single().VisitId == pending!.VisitId, "W1 single commit on leave");

            Click(RowControl<Button>(comicCategory));
            await Wait(() => browser.IsLoaded && library.VisibleItems.Any(row => row.Item.Id == comic.Id));
            ((ListBox)browser.FindName("FileList")).SelectedItem = library.VisibleItems.Single(row => row.Item.Id == comic.Id);
            var manual = (Button)browser.FindName("ManualOpenButton");
            await Wait(() => manual.IsEnabled);
            _ = main.Dispatcher.BeginInvoke(new Action(() => Click(manual)));
            await Wait(() => main.Viewing is { } v && v.Current is not null && Ready(v));
            view = main.Viewing!;
            Check(view.Coordinator.View.Pending?.Origin == VisitOrigin.Manual &&
                view.Coordinator.View.Selected.Count == 0 && view.Current!.Item.Id == comic.Id,
                "W1 manual open ignores random selection and recent history");
            await view.RequestCloseAsync();
            await Wait(() => main.Viewing is null);

            var empty = new ViewingWindow(db, initialCategoryIds: [video.CategoryId]);
            empty.Show();
            await Wait(() => Ready(empty) && Status(empty).Length > 0);
            Check(Status(empty).Contains("후보가 없습니다") && empty.Coordinator.View.Pending is null,
                "W1 exhausted selection does not widen the draw or create a visit");
            await empty.RequestCloseAsync();

            bool rejected = false;
            try { _ = new ViewingWindow(db, initialManualItemId: comic.Id, initialCategoryIds: [comic.CategoryId]); }
            catch (ArgumentException) { rejected = true; }
            Check(rejected, "W1 rejects simultaneous random and manual requests");

            Click((Button)browser.FindName("ManageFolders"));
            db.SaveCategory(videoCategory with { IsEnabled = false });
            Click((Button)main.FindName("BackToLibrary"));
            await Wait(() => browser.IsVisible);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var disabled = picker.Items.Cast<Category>().Single(c => c.Id == video.CategoryId);
            Check(!RowControl<CheckBox>(disabled).IsEnabled && RowControl<Button>(disabled).IsEnabled &&
                picker.SelectedItems.Count == 0 && !start.IsEnabled, "W2 disabled category remains browsable but leaves the draw");
            var requested = new[] { comic.CategoryId, video.CategoryId };
            var invalid = new ViewingWindow(db, initialCategoryIds: requested);
            requested[1] = comic.CategoryId;
            invalid.Show();
            await Wait(() => Ready(invalid) && Status(invalid).Length > 0);
            Check(invalid.Coordinator.View.Pending is null && Status(invalid).Contains("활성 분류"),
                "W1 never silently narrows an invalid selection");
            await invalid.RequestCloseAsync();

            db.SaveSettings(new(0));
            PreparedVideo.SetPrivacyMuted(true);
            var hidden = new ViewingWindow(db, initialCategoryIds: [comic.CategoryId]);
            hidden.Show();
            await Wait(() => Ready(hidden) && Status(hidden).Length > 0);
            PreparedVideo.SetPrivacyMuted(false);
            hidden.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(hidden.Coordinator.View.Pending is null && Status(hidden).Contains("숨김"),
                "W1 restore does not restart a hidden request");
            await hidden.RequestCloseAsync();

            var delayed = new ViewingAccess(db, accessible: (_, token) => Task.Delay(TimeSpan.FromSeconds(5), token));
            var waiting = new ViewingWindow(db, initialManualItemId: comic.Id, access: delayed);
            try
            {
                waiting.Show();
                var cancel = (Button)waiting.FindName("CancelButton");
                await Wait(() => cancel.IsVisible && waiting.Coordinator.PreparingToken is not null);
                Click(cancel);
                await Wait(() => Ready(waiting));
                Check(!cancel.IsVisible && Status(waiting).Contains("취소") && waiting.Coordinator.View.Pending is null,
                    "W3 cancellation during delayed file access clears the action and creates no visit");
            }
            finally { await waiting.RequestCloseAsync(); }

            var exiting = new ViewingWindow(db, initialCategoryIds: [comic.CategoryId]);
            exiting.BeginApplicationClosing();
            exiting.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            Check(exiting.Coordinator.View.Pending is null, "W1 closing blocks initial navigation");
            await exiting.RequestCloseAsync();

            using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={Path.Combine(root, "library.db")};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM AppSettings";
            command.ExecuteNonQuery();
            var failed = new ViewingWindow(db, initialCategoryIds: [comic.CategoryId]);
            failed.Show();
            await Wait(() => Ready(failed) && Status(failed).Length > 0);
            Check(failed.Coordinator.View.Pending is null && ((ListBox)failed.FindName("Categories")).Items.Count == 0,
                "W1 settings failure stops before selecting or navigating");
            await failed.RequestCloseAsync();
        }
        finally
        {
            release.TrySetResult();
            PreparedVideo.SetPrivacyMuted(false);
            if (main.Viewing is { } open) await open.RequestCloseAsync();
            await main.StopScanningAsync();
            main.Close();
        }
    }
    private static void ClickOn(ViewingWindow window, string label) => Descendants(window).OfType<Button>()
        .Single(button => Equals(button.Content, label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static async Task ClickOnAndWait(ViewingWindow window, string label, Func<bool> condition)
    {
        ClickOn(window, label);
        await Wait(condition);
    }

    private static async Task SelectFromLibraryAsync(ViewingWindow host, Category category, MediaItem item)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            try
            {
                var dialog = Application.Current.Windows.OfType<Window>()
                    .Single(window => window.Title == "라이브러리에서 파일 선택");
                var browser = (LibraryBrowserView)dialog.Content;
                var viewModel = (RandomMultimediaManager.App.ViewModels.LibraryBrowserViewModel)browser.DataContext;
                await Wait(() => viewModel.Categories.Count > 0 && viewModel.VisibleItems.Count > 0);
                var picker = (ComboBox)browser.FindName("CategoryPicker");
                picker.SelectedItem = viewModel.Categories.Single(value => value.Id == category.Id);
                await Wait(() => viewModel.VisibleItems.Any(row => row.Item.Id == item.Id));
                var list = (ListBox)browser.FindName("FileList");
                list.SelectedItem = viewModel.VisibleItems.Single(row => row.Item.Id == item.Id);
                await Wait(() => viewModel.SelectedItem?.Item.Id == item.Id);
                Descendants(browser).OfType<Button>().Single(button => Equals(button.Content, "감상 열기"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        };
        timer.Start();
        ClickOn(host, "다른 파일 열기…");
        await completion.Task;
        await Wait(() => !Application.Current.Windows.OfType<Window>()
                .Any(window => window.Title == "라이브러리에서 파일 선택")
            && ((FrameworkElement)host.FindName("SessionControls")).IsEnabled);
    }

    private static async Task RequestExitWithLibraryOpenAsync(ViewingWindow host)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            try
            {
                _ = Application.Current.Windows.OfType<Window>()
                    .Single(window => window.Title == "라이브러리에서 파일 선택");
                host.SetExitRequested(true);
                completion.SetResult();
            }
            catch (Exception ex) { completion.SetException(ex); }
        };
        timer.Start();
        ClickOn(host, "다른 파일 열기…");
        await completion.Task;
        await Wait(() => !Application.Current.Windows.OfType<Window>()
                .Any(window => window.Title == "라이브러리에서 파일 선택")
            && !((FrameworkElement)host.FindName("SessionControls")).IsEnabled);
        host.SetExitRequested(false);
        await Wait(() => ((FrameworkElement)host.FindName("SessionControls")).IsEnabled);
    }
}

// Exercise App's real SessionEnding routing without starting the user's production database.
internal sealed class VerificationApp : RandomMultimediaManager.App.App
{
    protected override void OnStartup(StartupEventArgs e) { }
    public void RaiseSessionEnding(SessionEndingCancelEventArgs e) => base.OnSessionEnding(e);
}
