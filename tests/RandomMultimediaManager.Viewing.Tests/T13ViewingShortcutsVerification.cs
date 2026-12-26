using System.Globalization;
using System.IO.Compression;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using Microsoft.Data.Sqlite;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Deletion;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Sessions;
using RandomMultimediaManager.App.Viewing;
using RandomMultimediaManager.Core;
using SkiaSharp;
using MediaType = RandomMultimediaManager.Core.MediaType;

internal static class T13ViewingShortcutsVerification
{
    public static async Task Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "rmm-t13-shortcuts-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        ViewingWindow window = null!;
        LibraryDatabase? database = null;
        PrivacyWindows? privacy = null;
        try
        {
            database = LibraryDatabase.Open(Path.Combine(root, "library.db"));
            LibraryDatabase db = database;
            int deleteCalls = 0;
            var comicCategory = new Category(Guid.NewGuid(), "T13 Comics", MediaType.Comic);
            var videoCategory = new Category(Guid.NewGuid(), "T13 Videos", MediaType.Video);
            db.SaveCategory(comicCategory);
            db.SaveCategory(videoCategory);
            string sourcePath = Path.GetFullPath(root);
            string sourceKey = sourcePath.ToUpperInvariant();
            db.AddSource(new CategorySource(Guid.NewGuid(), comicCategory.Id, sourcePath, sourceKey));
            db.AddSource(new CategorySource(Guid.NewGuid(), videoCategory.Id, sourcePath, sourceKey));

            MediaItem AddItem(Category category, string path)
            {
                var file = new FileInfo(path);
                var item = new MediaItem(Guid.NewGuid(), category.Id, category.MediaType,
                    file.FullName, file.FullName.ToUpperInvariant(), file.Length, file.LastWriteTimeUtc.Ticks);
                db.ApplyObservedItems([item], []);
                return item;
            }

            string comicPath1 = CreateComic(root, "first.cbz", 7);
            string comicPath2 = CreateComic(root, "second.cbz", 7);
            string videoPath = Path.Combine(root, "delete-copy.mp4");
            File.Copy(Path.Combine(AppContext.BaseDirectory, "silent.mp4"), videoPath);
            AddItem(comicCategory, comicPath1);
            AddItem(comicCategory, comicPath2);
            var video = AddItem(videoCategory, videoPath);

            var journal = new T15NativeVerification.FaultJournal(Path.Combine(root, "delete-journal"));
            var deletions = new DeletionService(db, journal, record =>
                {
                    deleteCalls++;
                    File.Delete(record.Path);
                    return Task.FromResult(new FileDeletionResult(DeletionOutcome.Succeeded));
                });
            await deletions.InitializeAsync();
            var record = await deletions.PrepareAsync(video.PathKey, DeletionMode.Permanent);
            journal.FailRemove = true;
            await deletions.RecordResultAsync(record, new(DeletionOutcome.Cancelled));
            journal.FailRemove = false;

            window = new ViewingWindow(db, deletions) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
            window.Show();
            await Wait(() => ((ListBox)window.FindName("Categories")).Items.Count == 2
                && ((FrameworkElement)window.FindName("SessionControls")).IsEnabled, "T13 category and session controls loaded");
            var recover = (Button)window.FindName("RecoveryButton");
            Check(recover.IsVisible && recover.IsEnabled && deletions.Pending.Count == 1, "W3 outstanding journal exposes recovery");
            recover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => !GetField<bool>(window, "busy"), "W3 recovery finished");
            Check(!recover.IsVisible && deletions.Pending.Count == 0 && deleteCalls == 0 && File.Exists(videoPath),
                "W3 retry clears the cancelled journal without invoking file deletion");
            var categoryPicker = (ListBox)window.FindName("Categories");
            categoryPicker.SelectedItems.Add(categoryPicker.Items.Cast<Category>().Single(item => item.Id == comicCategory.Id));
            Check(categoryPicker.SelectedItems.Count == 1, "T13 comic category is selected from the bound items");
            ClickButton(window, "랜덤 시작");
            await Wait(() => window.Current?.Item.CategoryId == comicCategory.Id
                && window.Coordinator.View.Phase == SessionPhase.Active && !GetField<bool>(window, "busy"),
                "T13 comic session opened");
            FocusCommandButton(window);

            Guid initialComicId = window.Current!.Item.Id;
            bool favoriteBefore = db.GetItems(comicCategory.Id).Single(item => item.Id == initialComicId).IsFavorite;
            var favoriteKey = PressKey(window, Key.F);
            await Wait(() => db.GetItems(comicCategory.Id).Single(item => item.Id == initialComicId).IsFavorite != favoriteBefore
                && !GetField<bool>(window, "busy"),
                "T13 F toggles favorite through existing command");
            Check(favoriteKey.Handled, "T13 handled favorite key is consumed");
            bool favoriteAfter = db.GetItems(comicCategory.Id).Single(item => item.Id == initialComicId).IsFavorite;
            Check(Route(window, Key.F, ModifierKeys.None, true) && db.GetItems(comicCategory.Id)
                .Single(item => item.Id == initialComicId).IsFavorite == favoriteAfter,
                "T13 favorite key repeat is ignored");

            PressKey(window, Key.I);
            await Wait(() => window.Coordinator.View.Pending?.SuppressHistory == true && !GetField<bool>(window, "busy"),
                "T13 I excludes the current visit");
            Route(window, Key.I, ModifierKeys.None, true);
            Check(window.Coordinator.View.Pending?.SuppressHistory == true, "T13 history-exclusion repeat is ignored");
            PressKey(window, Key.I);
            await Wait(() => window.Coordinator.View.Pending?.SuppressHistory == false && !GetField<bool>(window, "busy"),
                "T13 I restores normal visit recording");

            var comicContent = window.Current!.ComicContent!;
            Check(!FindElement<TextBlock>(comicContent, c => c.Name == "StatusText").Text.Contains("여세요") &&
                DockPanel.GetDock(FindElement<Border>(comicContent, c => c.Name == "Toolbar")) == Dock.Bottom,
                "W3 embedded comic replaces the open prompt with page tools below the image");
            var displayMode = FindElement<ComboBox>(comicContent, control => control.Name == "DisplayModeBox");
            var zoomText = FindElement<TextBlock>(comicContent, control => control.Name == "ZoomText");
            var fitMode = FindElement<ComboBox>(comicContent, control => control.Name == "FitModeBox");
            var direction = FindElement<ComboBox>(comicContent, control => control.Name == "DirectionBox");
            var originalWidth = window.Width;
            window.Width = window.MinWidth;
            foreach (var choice in direction.Items.Cast<ComboBoxItem>())
            {
                direction.SelectedItem = choice;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var label = FindElement<ContentPresenter>(direction, p => p.IsVisible && Equals(p.Content, choice.Content));
                var text = new FormattedText((string)choice.Content, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(direction.FontFamily, direction.FontStyle, direction.FontWeight, direction.FontStretch),
                    direction.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(direction).PixelsPerDip);
                Check(label.ActualWidth + 1 >= text.Width && direction.TranslatePoint(new Point(direction.ActualWidth, 0), window).X <= window.ActualWidth,
                    $"Comic reading direction fits at minimum width: {choice.Tag}");
            }
            direction.SelectedIndex = 0;
            window.Width = originalWidth;
            displayMode.SelectedItem = displayMode.Items.Cast<ComboBoxItem>()
                .Single(item => Equals(item.Tag?.ToString(), "SinglePage"));
            int page = window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex!.Value;
            var pageDown = PressKey(window, Key.PageDown);
            await Wait(() => window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page + 1
                && !GetField<bool>(window, "busy"),
                "T13 PageDown moves one comic page");
            Check(pageDown.Handled, "T13 comic page key is consumed once by the common window");
            PressKey(window, Key.PageUp);
            await Wait(() => window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page
                && !GetField<bool>(window, "busy"),
                "T13 PageUp moves to the previous comic page");

            displayMode.SelectedItem = displayMode.Items.Cast<ComboBoxItem>()
                .Single(item => Equals(item.Tag?.ToString(), "TwoPage"));
            await window.Current!.WhenIdleAsync();
            await Wait(() => !GetField<bool>(window, "busy"), "T13 display mode transition completed");
            page = window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex!.Value;
            Route(window, Key.PageDown, ModifierKeys.None, false);
            await Wait(() => window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page + 2
                && !GetField<bool>(window, "busy"),
                "T13 PageDown preserves the existing two-page spread movement");
            page += 2;
            SetField(window, "busy", true);
            Route(window, Key.PageDown, ModifierKeys.None, true);
            Route(window, Key.PageDown, ModifierKeys.None, true);
            SetField(window, "busy", false);
            Check(window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page,
                "T13 page repeat during Busy does not queue another page operation");

            Check(Route(window, Key.Add, ModifierKeys.Control, true), "T13 Ctrl+numpad Add is recognized");
            Check(Route(window, Key.Add, ModifierKeys.Control, true), "T13 repeated comic zoom input is admitted without queuing");
            await Wait(() => zoomText.Text == "121%", "T13 repeated comic zoom applies each admitted step without a queued backlog");
            Check(Route(window, Key.OemPlus, ModifierKeys.Control | ModifierKeys.Shift, false),
                "T13 Ctrl+Plus accepts the shifted OEM plus key");
            await Wait(() => zoomText.Text == "133%", "T13 Ctrl+Plus zooms using the existing scale");
            Check(!Route(window, Key.OemMinus, ModifierKeys.Control | ModifierKeys.Shift, false),
                "T13 unrelated Ctrl+Shift+Minus is not treated as Ctrl+Minus");
            Check(Route(window, Key.OemMinus, ModifierKeys.Control, false), "T13 Ctrl+Minus is recognized");
            await Wait(() => zoomText.Text == "121%", "T13 Ctrl+Minus uses the existing zoom scale");
            Check(Route(window, Key.D0, ModifierKeys.Control, false), "T13 Ctrl+0 is recognized");
            bool IsWindowFit() => fitMode.SelectedItem is ComboBoxItem selected &&
                Equals(selected.Tag, "FitWindow") && zoomText.Text.Length == 0;
            await Wait(IsWindowFit, "T13 Ctrl+0 selects the existing window fit mode");
            ClickButton(window, "+");
            Check(fitMode.SelectedIndex == -1 && zoomText.Text == "110%", "Manual zoom clears the preset");
            ClickButton(window, "−");
            Check(zoomText.Text == "100%", "Zoom-out button uses the existing zoom scale");
            fitMode.SelectedItem = fitMode.Items.Cast<ComboBoxItem>().Single(item => Equals(item.Tag, "FitWindow"));
            Check(IsWindowFit(), "Choosing window fit again exits manual zoom");
            Check(!Route(window, Key.F, ModifierKeys.Control, false), "T13 modified letter is not treated as an unmodified shortcut");

            var days = (TextBox)window.FindName("Days");
            Keyboard.Focus(days);
            bool inputFavoriteBefore = db.GetItems(comicCategory.Id).Single(item => item.Id == initialComicId).IsFavorite;
            var textInputKey = PressKey(window, Key.F);
            Check(!textInputKey.Handled && db.GetItems(comicCategory.Id)
                .Single(item => item.Id == initialComicId).IsFavorite == inputFavoriteBefore,
                "T13 does not steal a key from a text input");
            var resumeMode = (ComboBox)window.FindName("ResumeModeBox");
            Keyboard.Focus(resumeMode);
            page = window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex!.Value;
            var selectionInputKey = PressKey(window, Key.PageDown);
            Check(!selectionInputKey.Handled
                && window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page,
                "T13 preserves selection-box key handling");
            Keyboard.Focus(categoryPicker);
            page = window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex!.Value;
            var listInputKey = PressKey(window, Key.PageDown);
            Check(!listInputKey.Handled && window.Current!.Capture(window.Coordinator.View.ActiveToken!).ComicPageIndex == page,
                "T13 preserves list-box page-key handling");
            FocusCommandButton(window);
            SetField(window, "imeComposing", true);
            var imeKey = PressKey(window, Key.F);
            SetField(window, "imeComposing", false);
            Check(!imeKey.Handled && db.GetItems(comicCategory.Id)
                .Single(item => item.Id == initialComicId).IsFavorite == inputFavoriteBefore,
                "T13 suppresses shortcuts during IME composition");

            Guid currentComicId = window.Current!.Item.Id;
            SetField(window, "busy", true);
            Check(Route(window, Key.N, ModifierKeys.None, false), "T13 next key is recognized while busy");
            Check(window.Current!.Item.Id == currentComicId, "T13 busy state blocks the keyboard navigation command");
            SetField(window, "busy", false);

            using (var connection = new SqliteConnection($"Data Source={Path.Combine(root, "library.db")};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "CREATE TRIGGER t13_fail_visit BEFORE INSERT ON VisitCommit BEGIN SELECT RAISE(ABORT, 'injected T13 failure'); END;";
                command.ExecuteNonQuery();
            }
            Guid saveFailedComicId = window.Current!.Item.Id;
            Guid saveFailedVisitId = window.Coordinator.View.Pending!.VisitId;
            var failedNavigationKey = PressKey(window, Key.N);
            await Wait(() => window.Coordinator.View.Phase == SessionPhase.SaveFailed && !GetField<bool>(window, "busy"),
                "T13 injected visit save failure became visible");
            Check(failedNavigationKey.Handled && !((FrameworkElement)window.FindName("SessionControls")).IsEnabled
                && window.Current?.Item.Id == saveFailedComicId
                && window.Coordinator.View.Pending?.VisitId == saveFailedVisitId,
                "T13 SaveFailed navigation key preserves the frozen visit and cannot navigate");
            Check(((Button)window.FindName("RetryButton")).IsVisible && ((Button)window.FindName("ResumeButton")).IsVisible
                && !((Button)window.FindName("CancelButton")).IsVisible, "W3 save failure exposes both recovery actions");
            var showDetail = (System.Windows.Controls.Primitives.ToggleButton)window.FindName("ShowDetail");
            Check(!showDetail.IsVisible && ((TextBlock)window.FindName("Status")).Text.Contains("저장하지 못했습니다"),
                "W3 confirmed rollback shows recovery guidance without empty details");
            ClickButton(window, "저장 재시도");
            await Wait(() => !GetField<bool>(window, "busy"), "W3 repeated save completed");
            Check(window.Coordinator.View.Phase == SessionPhase.SaveFailed
                && window.Coordinator.View.Pending?.VisitId == saveFailedVisitId
                && ((Button)window.FindName("RetryButton")).IsEnabled && ((Button)window.FindName("ResumeButton")).IsVisible,
                "W3 a second failed save retains the same visit and recovery actions");
            WindowStyle failedStyle = window.WindowStyle;
            WindowState failedWindowState = window.WindowState;
            var failedFullscreenKey = PressKey(window, Key.F11);
            Check(failedFullscreenKey.Handled && window.WindowStyle == failedStyle && window.WindowState == failedWindowState,
                "T13 SaveFailed F11 cannot change the viewing window state");
            using (var connection = new SqliteConnection($"Data Source={Path.Combine(root, "library.db")};Pooling=False"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = "DROP TRIGGER t13_fail_visit;";
                command.ExecuteNonQuery();
            }
            ClickButton(window, "저장 취소 후 감상 복귀");
            await Wait(() => !GetField<bool>(window, "busy"), "W3 resume finished");
            Check(!((Button)window.FindName("ResumeButton")).IsVisible && !showDetail.IsVisible
                && window.Coordinator.View.Phase == SessionPhase.Active
                && window.Coordinator.View.Pending?.VisitId == saveFailedVisitId,
                "T13 SaveFailed recovery resumes the existing visit without committing navigation");

            PressKey(window, Key.F11);
            Check(window.WindowStyle == WindowStyle.None && window.WindowState == WindowState.Maximized,
                "T13 F11 enters borderless fullscreen");
            var toolbar = FindElement<Border>(comicContent, control => control.Name == "Toolbar");
            Check(GetField<DispatcherTimer>(window, "fullscreenControlsTimer").Interval == TimeSpan.FromSeconds(3),
                "T13 fullscreen inactivity interval remains three seconds");
            // Fullscreen layout can deliver a late mouse activity event on a CI desktop.
            // Observe the actual transition while retaining the exact interval assertion.
            var idleDeadline = DateTime.UtcNow.AddSeconds(8);
            while ((((FrameworkElement)window.FindName("TopChrome")).Visibility != Visibility.Collapsed
                || toolbar.Visibility != Visibility.Collapsed) && DateTime.UtcNow < idleDeadline)
                await Task.Delay(25);
            Check(((FrameworkElement)window.FindName("TopChrome")).Visibility == Visibility.Collapsed
                && ((FrameworkElement)window.FindName("BottomChrome")).Visibility == Visibility.Collapsed
                && toolbar.Visibility == Visibility.Collapsed,
                "T13 fullscreen auto-hides common and comic controls after three idle seconds");
            // Re-hit-testing a stationary cursor must not undo the idle transition.
            RaiseMouseMove(window);
            Check(((FrameworkElement)window.FindName("BottomChrome")).Visibility == Visibility.Collapsed,
                "W3 stationary mouse event keeps fullscreen controls hidden");
            SetField(window, "lastFullscreenPointer", Mouse.GetPosition(window) + new Vector(1, 0));
            RaiseMouseMove(window);
            Check(((FrameworkElement)window.FindName("TopChrome")).Visibility == Visibility.Visible
                && ((FrameworkElement)window.FindName("BottomChrome")).Visibility == Visibility.Visible
                && toolbar.Visibility == Visibility.Visible,
                "T13 mouse movement restores fullscreen controls");

            privacy = new PrivacyWindows();
            privacy.Hide();
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            Check(privacy.Hidden && !PrivacyWindows.IsWindowVisible(hwnd), "T13 T16 privacy hide hides fullscreen window");
            privacy.Restore();
            await Wait(() => PrivacyWindows.IsWindowVisible(hwnd), "T13 T16 privacy restore shows fullscreen window");
            Check(window.WindowStyle == WindowStyle.None && window.WindowState == WindowState.Maximized,
                "T13 privacy restore preserves fullscreen style and state");
            privacy.Dispose();
            privacy = null;
            PressKey(window, Key.Escape);
            Check(window.WindowStyle == WindowStyle.SingleBorderWindow && window.WindowState == WindowState.Normal,
                "T13 Escape exits fullscreen after privacy restore");
            var normalEscape = PressKey(window, Key.Escape);
            Check(!normalEscape.Handled && window.IsVisible, "T13 Escape does not close or hide a normal window");

            categoryPicker.SelectedItems.Clear();
            categoryPicker.SelectedItems.Add(categoryPicker.Items.Cast<Category>().Single(item => item.Id == videoCategory.Id));
            Check(categoryPicker.SelectedItems.Count == 1, "T13 video category is selected from the bound items");
            ClickButton(window, "랜덤 시작");
            await Wait(() => window.Current?.Video is not null
                && window.Current!.Item.Id == video.Id
                && window.Coordinator.View.Phase == SessionPhase.Active && !GetField<bool>(window, "busy"),
                "T13 video session opened");
            FocusCommandButton(window);
            var videoMedia = window.Current!;
            videoMedia.Video!.SetPaused(videoMedia.VideoVisit, true);
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).State == VLCState.Paused,
                "T13 video is paused for keyboard checks");

            FocusCommandButton(window);
            var startButton = FindElement<Button>(window, button => Equals(button.Content, "랜덤 시작"));
            Check(ReferenceEquals(Keyboard.FocusedElement, startButton), "T13 video shortcut uses a non-input keyboard focus");
            Check(((FrameworkElement)window.FindName("VideoControls")).IsEnabled, "T13 video controls are enabled before Space");
            Check(((FrameworkElement)window.FindName("VideoSurface")).ActualHeight > 0 &&
                ((FrameworkElement)window.FindName("VideoControls")).IsVisible, "W3 video surface and controls are visible together");
            var playKey = PressKey(window, Key.Space);
            if (!playKey.Handled)
                Console.Error.WriteLine($"T13 Space modifiers={Keyboard.Modifiers}, focus={Keyboard.FocusedElement}, ime={GetField<bool>(window, "imeComposing")}, enabled={window.IsEnabled}, modal={GetField<int>(window, "modalInputDepth")}, privacy={RandomMultimediaManager.App.Video.PreparedVideo.PrivacyMuted}");
            Check(playKey.Handled, "T13 Space is consumed for the active video");
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).State == VLCState.Playing
                && ((FrameworkElement)window.FindName("VideoControls")).IsEnabled,
                "T13 Space plays a paused video through the existing command");
            var spaceRepeat = Route(window, Key.Space, ModifierKeys.None, true);
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).State == VLCState.Playing
                && ((FrameworkElement)window.FindName("VideoControls")).IsEnabled,
                "T13 Space auto-repeat does not toggle playback again");
            Check(spaceRepeat, "T13 repeated Space is consumed");
            FocusCommandButton(window);
            PressKey(window, Key.Space);
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).State == VLCState.Paused
                && ((FrameworkElement)window.FindName("VideoControls")).IsEnabled,
                "T13 Space pauses a playing video");

            var volume = (Slider)window.FindName("Volume");
            volume.Value = 50;
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Volume == 50
                && ((FrameworkElement)window.FindName("VideoControls")).IsEnabled, "T13 video volume control completed");
            Keyboard.Focus(volume);
            var focusedVolume = volume.Value;
            var sliderInputKey = PressKey(window, Key.Up);
            Check(!sliderInputKey.Handled && volume.Value == focusedVolume,
                "T13 preserves slider key handling");
            FocusCommandButton(window);
            PressKey(window, Key.Up);
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Volume == 55
                && videoControlsEnabled(window),
                "T13 Up raises video volume by five");
            PressKey(window, Key.Down);
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Volume == 50
                && videoControlsEnabled(window),
                "T13 Down lowers video volume by five");
            Check(Route(window, Key.Up, ModifierKeys.None, true), "T13 repeated volume input is admitted");
            await Wait(() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Volume == 55
                && videoControlsEnabled(window),
                "T13 volume repeat uses the existing range");

            var videoSnapshot = videoMedia.Video!.Snapshot(videoMedia.VideoVisit);
            long seed = 500;
            Check(videoSnapshot.Seekable && videoMedia.Video!.Seek(videoMedia.VideoVisit, seed), "T13 video supports range-limited seek");
            await Wait(() => Math.Abs(videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Progress.VideoPositionMs!.Value - seed) < 750
                && videoControlsEnabled(window), "T13 direct test seek reached its starting point");
            long seekStart = videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Progress.VideoPositionMs!.Value;
            PressKey(window, Key.Right);
            long afterRight = Math.Min(seekStart + 5000, videoSnapshot.DurationMs);
            await Wait(() => Math.Abs(videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Progress.VideoPositionMs!.Value - afterRight) < 250
                && videoControlsEnabled(window),
                "T13 Right seeks forward five seconds within duration");
            PressKey(window, Key.Left);
            long afterLeft = Math.Max(0, afterRight - 5000);
            await Wait(() => Math.Abs(videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Progress.VideoPositionMs!.Value - afterLeft) < 250
                && videoControlsEnabled(window),
                "T13 Left seeks back five seconds within duration");

            var timeline = (Slider)window.FindName("Position");
            long VideoPosition() => videoMedia.Video!.Snapshot(videoMedia.VideoVisit).Progress.VideoPositionMs!.Value;
            await Wait(() => timeline.IsEnabled && Math.Abs(timeline.Value - afterLeft) < 250 &&
                timeline.Maximum == videoSnapshot.DurationMs, "Paused timeline caught up");
            double target = Math.Min(timeline.Value + 5000, timeline.Maximum);
            Slider.IncreaseSmall.Execute(null, timeline);
            await Wait(() => Math.Abs(VideoPosition() - target) < 250 && videoControlsEnabled(window),
                "Timeline keyboard step seeks by five seconds");
            var thumb = FindElement<Thumb>(timeline, t => t.IsVisible);
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            timeline.Value = 1250;
            Check(!GetField<bool>(window, "busy") && Math.Abs(VideoPosition() - target) < 250,
                "Dragging the timeline defers seek until release");
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            await Wait(() => Math.Abs(VideoPosition() - 1250) < 250 && videoControlsEnabled(window),
                "Releasing the timeline seeks to the selected position");
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            timeline.Value = 3200;
            thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, true) { RoutedEvent = Thumb.DragCompletedEvent });
            await Wait(() => Math.Abs(timeline.Value - 1250) < 250 && Math.Abs(VideoPosition() - 1250) < 250,
                "Canceled timeline drag reverts to playback without seeking");

            bool muteBefore = videoMedia.Video!.AppMuted;
            var muteKey = PressKey(window, Key.M);
            await Wait(() => videoMedia.Video!.AppMuted != muteBefore
                && videoControlsEnabled(window),
                "T13 M toggles app mute through the existing command");
            Check(muteKey.Handled && Route(window, Key.M, ModifierKeys.None, true)
                && videoMedia.Video!.AppMuted != muteBefore,
                "T13 mute auto-repeat is consumed without a second toggle");

            var videoControls = (FrameworkElement)window.FindName("VideoControls");
            PressKey(window, Key.F11);
            Check(GetField<DispatcherTimer>(window, "fullscreenControlsTimer").Interval == TimeSpan.FromSeconds(3),
                "T13 fullscreen inactivity interval remains three seconds");
            // Fullscreen layout can deliver a late mouse activity event on a CI desktop.
            // Observe the actual transition while retaining the exact interval assertion.
            var videoIdleDeadline = DateTime.UtcNow.AddSeconds(8);
            while ((((FrameworkElement)window.FindName("TopChrome")).Visibility != Visibility.Collapsed
                || videoControls.Visibility != Visibility.Collapsed) && DateTime.UtcNow < videoIdleDeadline)
                await Task.Delay(25);
            Check(((FrameworkElement)window.FindName("TopChrome")).Visibility == Visibility.Collapsed
                && ((FrameworkElement)window.FindName("BottomChrome")).Visibility == Visibility.Collapsed
                && videoControls.Visibility == Visibility.Collapsed,
                "T13 fullscreen auto-hides video controls");
            PressKey(window, Key.M);
            Check(videoControls.Visibility == Visibility.Visible,
                "T13 keyboard input restores fullscreen video controls");
            await Wait(() => videoControlsEnabled(window), "T13 fullscreen video command completed");
            PressKey(window, Key.Escape);
            Check(window.WindowStyle == WindowStyle.SingleBorderWindow && window.WindowState == WindowState.Normal,
                "T13 video fullscreen exits with Escape");

            var deleteButton = (Button)window.FindName("DeleteButton");
            db.QuarantineDeletion(video.PathKey);
            Invoke(window, "Controls");
            Check(!deleteButton.IsEnabled, "T13 quarantined file keeps the existing delete button disabled");
            Check(Route(window, Key.Delete, ModifierKeys.None, false) && deleteCalls == 0,
                "T13 Delete shortcut cannot bypass deletion quarantine");
            db.ReleaseDeletion(video.PathKey);
            Invoke(window, "Controls");
            await Wait(() => deleteButton.IsEnabled && !GetField<bool>(window, "busy"),
                "T13 delete control is re-enabled after Busy and quarantine clear");
            Check(deleteButton.IsEnabled, "T13 delete button reopens after the quarantine is released");

            int dialogsBefore = Application.Current.Windows.OfType<DeleteConfirmationWindow>().Count();
            Check(Route(window, Key.Delete, ModifierKeys.None, true), "T13 repeated Delete is consumed without opening a dialog");
            Check(Application.Current.Windows.OfType<DeleteConfirmationWindow>().Count() == dialogsBefore,
                "T13 repeated Delete opens no duplicate confirmation");

            int cancellationCount = 0;
            bool modalKeyConsumed = false;
            bool favoriteBeforeModal = db.GetItems(videoCategory.Id).Single(item => item.Id == video.Id).IsFavorite;
            Guid modalCurrentId = window.Current!.Item.Id;
            var cancelTimer = ScheduleDialogAction(dialog =>
            {
                cancellationCount++;
                modalKeyConsumed = PressKey(window, Key.F).Handled || PressKey(window, Key.N).Handled;
                dialog.Close();
            });
            var cancelDeleteKey = PressKey(window, Key.Delete);
            cancelTimer.Stop();
            await Wait(() => !GetField<bool>(window, "busy"), "T13 canceled delete dialog returned");
            Check(cancelDeleteKey.Handled && cancellationCount == 1 && File.Exists(videoPath) && deleteCalls == 0
                && window.Current?.Item.Id == video.Id,
                "T13 Delete cancellation leaves test copy and visit untouched");
            Check(!modalKeyConsumed && window.Current?.Item.Id == modalCurrentId
                && db.GetItems(videoCategory.Id).Single(item => item.Id == video.Id).IsFavorite == favoriteBeforeModal,
                "T13 modal confirmation keeps parent window shortcuts inactive");

            int confirmationCount = 0;
            bool repeatedDeleteConsumed = false;
            var confirmTimer = ScheduleDialogAction(dialog =>
            {
                confirmationCount++;
                repeatedDeleteConsumed = Route(window, Key.Delete, ModifierKeys.None, true);
                var panel = (StackPanel)dialog.Content;
                var buttons = (StackPanel)panel.Children.OfType<StackPanel>().Single();
                buttons.Children.OfType<Button>().First(button => Equals(button.Content, "선택한 방법으로 삭제"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            PressKey(window, Key.Delete);
            confirmTimer.Stop();
            await Wait(() => !GetField<bool>(window, "busy") && deleteCalls == 1,
                "T13 confirmed test-copy deletion completed");
            Check(confirmationCount == 1 && repeatedDeleteConsumed && deleteCalls == 1 && !File.Exists(videoPath),
                "T13 one confirmed Delete executes once despite a repeated key");

            var brokenPath = Path.Combine(root, "broken.mp4");
            await File.WriteAllBytesAsync(brokenPath, [0, 0, 0, 8, 102, 116, 121, 112]);
            var broken = AddItem(videoCategory, brokenPath);
            var errorWindow = new ViewingWindow(db, initialManualItemId: broken.Id) { Owner = window };
            try
            {
                errorWindow.Show();
                await Wait(() => !GetField<bool>(errorWindow, "busy") &&
                    ((TextBlock)errorWindow.FindName("Status")).Text.Length > 0, "W3 invalid video finished");
                var details = (TextBox)errorWindow.FindName("Detail");
                var toggle = (System.Windows.Controls.Primitives.ToggleButton)errorWindow.FindName("ShowDetail");
                Check(errorWindow.Current is null && errorWindow.Coordinator.View.Pending is null &&
                    toggle.IsVisible && !details.IsVisible && !((TextBlock)errorWindow.FindName("Status")).Text.Contains('\n'),
                    "W3 invalid video keeps engine diagnostics folded without a visit");
                toggle.IsChecked = true;
                Check(details.IsVisible && details.IsReadOnly && details.Text.Contains('\n'),
                    "W3 full engine diagnostics are available on request");
            }
            finally { await errorWindow.RequestCloseAsync(); }
            Check(Route(window, Key.F2, ModifierKeys.None, false) == false,
                "T13 unrelated key is not consumed");
        }
        finally
        {
            privacy?.Restore();
            privacy?.Dispose();
            if (window is { IsVisible: true })
            {
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                window.Close();
                try { await Wait(() => closed, "T13 viewing window closed normally"); }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"T13 cleanup close failed: busy={GetField<bool>(window, "busy")}, " +
                        $"phase={window.Coordinator.View.Phase}, closeError={window.CloseError}: {ex}");
                }
            }
            database?.Dispose();
            try { Directory.Delete(root, recursive: true); }
            catch (Exception ex) { Console.Error.WriteLine("T13 temporary fixture cleanup failed: " + ex); }
        }
    }

    private static string CreateComic(string root, string fileName, int pages)
    {
        string path = Path.Combine(root, fileName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var bitmap = new SKBitmap(80, 100);
        bitmap.Erase(SKColors.DarkSlateBlue);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        for (int index = 0; index < pages; index++)
        {
            using var stream = archive.CreateEntry($"page-{index + 1:00}.png").Open();
            png.SaveTo(stream);
        }
        return path;
    }

    private static void ClickButton(DependencyObject root, string label) =>
        FindElement<Button>(root, button => Equals(button.Content, label))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void FocusCommandButton(Window window) =>
        Keyboard.Focus(FindElement<Button>(window, button => Equals(button.Content, "랜덤 시작")));

    private static bool videoControlsEnabled(Window window) =>
        ((FrameworkElement)window.FindName("VideoControls")).IsEnabled;

    private static KeyEventArgs PressKey(Window window, Key key)
    {
        var source = PresentationSource.FromVisual(window)
            ?? throw new InvalidOperationException("T13 WPF window has no presentation source.");
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(args);
        return args;
    }

    private static void RaiseMouseMove(Window window)
    {
        var args = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
        { RoutedEvent = Mouse.PreviewMouseMoveEvent };
        window.RaiseEvent(args);
    }

    private static bool Route(ViewingWindow window, Key key, ModifierKeys modifiers, bool isRepeat) =>
        (bool)(typeof(ViewingWindow).GetMethod("TryHandleShortcut", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("TryHandleShortcut"))
            .Invoke(window, [key, modifiers, isRepeat])!;

    private static void Invoke(ViewingWindow window, string methodName) =>
        (typeof(ViewingWindow).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(methodName)).Invoke(window, null);

    private static void SetField(ViewingWindow window, string fieldName, object value) =>
        (typeof(ViewingWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(fieldName)).SetValue(window, value);

    private static T GetField<T>(ViewingWindow window, string fieldName) =>
        (T)(typeof(ViewingWindow).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException(fieldName)).GetValue(window)!;

    private static DispatcherTimer ScheduleDialogAction(Action<DeleteConfirmationWindow> action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) =>
        {
            var dialog = Application.Current.Windows.OfType<DeleteConfirmationWindow>().FirstOrDefault();
            if (dialog is null) return;
            timer.Stop();
            action(dialog);
        };
        timer.Start();
        return timer;
    }

    private static T FindElement<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        if (root is T candidate && predicate(candidate)) return candidate;
        foreach (var child in GetChildren(root))
        {
            try { return FindElement(child, predicate); }
            catch (InvalidOperationException) { }
        }
        throw new InvalidOperationException($"T13 element not found: {typeof(T).Name}");
    }

    private static IEnumerable<DependencyObject> GetChildren(DependencyObject root)
    {
        foreach (object child in LogicalTreeHelper.GetChildren(root))
            if (child is DependencyObject node) yield return node;
        if (root is Visual)
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                yield return VisualTreeHelper.GetChild(root, index);
    }

    private static async Task Wait(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException(message);
            await Task.Delay(25);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Console.WriteLine("PASS " + message);
    }
}
