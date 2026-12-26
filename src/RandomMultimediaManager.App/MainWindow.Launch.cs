using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using RandomMultimediaManager.App.Data;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Scanning;
using RandomMultimediaManager.App.ViewModels;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App;

public partial class MainWindow
{
    private LaunchRequest? pendingFile;

    // Both entry points and the per-user pipe use this dispatcher-owned admission gate.
    internal FolderReply HandleLaunch(LaunchRequest request)
    {
        if (Lifecycle?.IsPrivacyHidden == true) return FolderReply.Hidden;
        if (Blocked && !(request.Action == LaunchAction.Manager && Lifecycle?.State == LifecycleState.ExitBlocked))
            return FolderReply.Busy;
        if (request.Action == LaunchAction.Manager)
        {
            ShowManager();
            return FolderReply.Accepted;
        }
        if (request.Action == LaunchAction.Player && Viewing is not null)
        {
            ActivatePlayer();
            return FolderReply.Accepted;
        }
        if (!CanStartFolder) return FolderReply.Busy;
        if (request.Action == LaunchAction.Player)
        {
            _ = StartViewingAsync(null, null, null, direct: true);
            return FolderReply.Accepted;
        }
        if (request.Target is not { } target) return FolderReply.Invalid;
        if (request.Action == LaunchAction.RandomFolder)
            return RequestFolder(target, direct: true) ? FolderReply.Accepted : FolderReply.Busy;
        if (request.Action == LaunchAction.AddFolder)
        {
            ShowManager();
            BeginFolderSetup(target, play: false);
            return FolderReply.Accepted;
        }

        if (Path.GetDirectoryName(target.Path) is not { Length: > 0 } parent) return FolderReply.Invalid;
        var folder = WindowsPath.Normalize(parent);
        if (request.Action == LaunchAction.RandomFileFolder)
            return RequestFolder(folder, direct: true, preferredType: FileType(target)) ? FolderReply.Accepted : FolderReply.Busy;
        if (request.Action == LaunchAction.AddFileFolder)
        {
            ShowManager();
            BeginFolderSetup(folder, play: false, preferredType: FileType(target));
            return FolderReply.Accepted;
        }

        RunFolderTask(async () =>
        {
            var matches = await Task.Run(() => database.GetFileMatches(target, FileType(target)));
            if (Blocked) return;
            if (matches is [{ Item: not null } match])
            {
                await UseFileAsync(request, match.Category.Id);
                return;
            }

            ShowManager();
            if (matches.Count == 0)
            {
                BeginFolderSetup(folder, play: false, preferredType: FileType(target), file: request);
                return;
            }
            pendingFile = request;
            LibraryPane.Visibility = Visibility.Collapsed;
            UpdateLibraryCommands();
            FileChoice.Visibility = Visibility.Visible;
            ChoiceFile.Text = Path.GetFileName(target.Path);
            ChoicePath.Text = folder.Path;
            FileCategories.ItemsSource = matches;
            FileCategories.SelectedIndex = matches.Count == 1 ? 0 : -1;
            UpdateFileChoice();
        });
        return FolderReply.Accepted;
    }

    private static MediaType FileType(WindowsPath file) =>
        LibraryScanner.IsTargetExtension(MediaType.Comic, file.Path) ? MediaType.Comic : MediaType.Video;

    private static string FileActionLabel(LaunchAction action) => action switch
    {
        LaunchAction.OpenFile => "이 파일 감상",
        LaunchAction.ManageFile => "라이브러리에서 보기",
        LaunchAction.FavoriteFile => "즐겨찾기 추가 또는 해제",
        LaunchAction.ExcludeForPeriod => "설정한 기간 동안 랜덤 제외 또는 해제",
        LaunchAction.ExcludeFile => "영구 랜덤 제외 또는 해제",
        _ => throw new ArgumentException("지원하지 않는 파일 명령입니다.")
    };

    private void FileCategoryChanged(object sender, SelectionChangedEventArgs e) => UpdateFileChoice();

    private void UpdateFileChoice()
    {
        if (pendingFile is not { } request || !FileChoice.IsVisible) return;
        var match = FileCategories.SelectedItem as LibraryDatabase.FileMatch;
        ConfirmChoice.IsEnabled = match is not null;
        ConfirmChoice.Content = "계속";
        string action = FileActionLabel(request.Action);
        if (match is null)
            ChoiceMessage.Text = $"여러 분류에 등록된 파일입니다. ‘{action}’에 사용할 분류 하나를 선택하세요.";
        else if (match.Item is null)
        {
            ChoiceMessage.Text = $"목록에 없는 파일입니다. 위 소스 폴더를 다시 스캔한 뒤 ‘{action}’을 진행합니다.";
            ConfirmChoice.Content = "스캔하고 계속";
        }
        else
        {
            ChoiceMessage.Text = $"선택한 분류 ‘{match.Category.Name}’에만 적용됩니다.";
            ConfirmChoice.Content = request.Action switch
            {
                LaunchAction.FavoriteFile => match.Item.IsFavorite ? "즐겨찾기 해제" : "즐겨찾기 추가",
                LaunchAction.ExcludeFile => match.Item.IsRandomExcluded ? "영구 랜덤 제외 해제" : "영구 랜덤 제외",
                LaunchAction.ExcludeForPeriod => match.ExcludedUntilUtc.HasValue ? "기간 제외 해제" : $"{match.ExclusionDays}일간 랜덤 제외",
                _ => action
            };
            if (request.Action == LaunchAction.ExcludeForPeriod && match.ExcludedUntilUtc is null && match.ExclusionDays == 0)
            {
                ConfirmChoice.IsEnabled = false;
                ConfirmChoice.Content = "기간 제외 꺼짐";
                ChoiceMessage.Text = "감상 설정에서 최근 감상 제외 기간을 1일 이상으로 지정하세요.";
            }
        }
    }

    private void FileChoiceKeyDown(object sender, KeyEventArgs e)
    {
        if (!FileChoice.IsEnabled || e.IsRepeat) return;
        if (e.Key == Key.Enter && FileCategories.IsKeyboardFocusWithin && ConfirmChoice.IsEnabled)
        {
            e.Handled = true;
            ConfirmFileChoice(sender, e);
            return;
        }
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        CancelFileChoice(sender, e);
    }

    private void CancelFileChoice(object sender, RoutedEventArgs e)
    {
        if (Blocked || !folderTask.IsCompleted) return;
        FinishFileChoice();
        LibraryBrowser.Search.Focus();
    }

    private void FinishFileChoice()
    {
        pendingFile = null;
        FileChoice.Visibility = Visibility.Collapsed;
        FileCategories.ItemsSource = null;
        LibraryPane.Visibility = Visibility.Visible;
        UpdateLibraryCommands();
    }

    private void ConfirmFileChoice(object sender, RoutedEventArgs e)
    {
        if (Blocked || !folderTask.IsCompleted || pendingFile is not { } request ||
            FileCategories.SelectedItem is not LibraryDatabase.FileMatch match) return;
        FinishFileChoice();
        RunFolderTask(async () =>
        {
            if (match.Item is null)
            {
                ShowLifecycleError("선택한 분류의 폴더를 스캔하고 있습니다.");
                var result = await Scans.ScanSourceAsync(match.Source.Id);
                if (Blocked) return;
                if (result.Status == LibraryScanStatus.Cancelled)
                {
                    ShowLifecycleError("스캔을 취소했습니다. 파일 요청을 다시 시도하세요.");
                    return;
                }
            }
            await UseFileAsync(request, match.Category.Id, match.Item is null ? null : match);
        });
    }

    private async Task UseFileAsync(LaunchRequest request, Guid categoryId, LibraryDatabase.FileMatch? choice = null)
    {
        var file = request.Target!;
        MediaItem item;
        string? status = null;
        using (var admission = await Scans.EnterExclusiveAsync())
        {
            if (Blocked) return;
            if (admission is null) throw new InvalidOperationException("다른 작업을 마친 뒤 다시 시도하세요.");
            // Resolve again after a category choice, folder registration or scan. Never
            // fall back to a different category or start random playback for a missing file.
            var matches = await Task.Run(() => database.GetFileMatches(file, FileType(file)));
            if (Blocked) return;
            if (matches.FirstOrDefault(m => m.Category.Id == categoryId)?.Item is not { } current ||
                database.GetDeletionIsolationSnapshot(includeCategories: true).IsCategoryBlocked(categoryId))
                throw new InvalidOperationException("선택한 분류에서 이 파일을 사용할 수 없습니다. 스캔 결과와 삭제 복구 상태를 확인하세요.");
            if (choice is not null && choice.Item != current)
                throw new IOException("선택한 파일 정보가 바뀌었습니다. 다시 선택하세요.");
            item = current;
            if (request.Action is LaunchAction.FavoriteFile or LaunchAction.ExcludeFile or LaunchAction.ExcludeForPeriod)
            {
                // A stale Explorer selection may refer to an old mapping or a replacement
                // file. Only edit flags for the indexed version on a confirmed storage root.
                var access = LibraryBrowser.Access!;
                var ticket = await Task.Run(() => access.CheckAsync(file.Path, CancellationToken.None));
                if (Blocked) return;
                bool verified = await Task.Run(async () =>
                {
                    var info = new FileInfo(file.Path);
                    return info.Exists && info.Length == item.FileSize &&
                        new DateTimeOffset(info.LastWriteTimeUtc).ToUnixTimeMilliseconds() == item.LastWriteTimeUtc &&
                        await access.RecheckAsync(file.Path, ticket, CancellationToken.None);
                });
                if (Blocked) return;
                if (!verified || !access.IsCurrent(ticket) || database.GetSessionItem(item.Id) != item ||
                    database.GetDeletionIsolationSnapshot(includeCategories: true).IsCategoryBlocked(categoryId))
                    throw new IOException("파일이나 연결 대상이 바뀌었습니다. 분류를 다시 스캔하세요.");
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            switch (request.Action)
            {
                case LaunchAction.FavoriteFile:
                    database.SetFavorite(item.Id, !item.IsFavorite);
                    status = item.IsFavorite ? "즐겨찾기에서 해제했습니다." : "즐겨찾기에 추가했습니다.";
                    break;
                case LaunchAction.ExcludeFile:
                    database.SetRandomExcluded(item.Id, !item.IsRandomExcluded);
                    status = item.IsRandomExcluded ? "영구 랜덤 제외를 해제했습니다." : "이 파일을 랜덤 감상에서 영구 제외했습니다.";
                    break;
                case LaunchAction.ExcludeForPeriod:
                    // An expiry while the choice was open must not turn release into a new period.
                    bool exclude = choice is null ? database.GetTemporaryExclusion(item.Id, now) is null
                        : choice.ExcludedUntilUtc is null;
                    var until = database.SetTemporaryExclusion(item.Id, exclude, now);
                    status = until is long end
                        ? $"{DateTimeOffset.FromUnixTimeMilliseconds(end).ToLocalTime():yyyy-MM-dd HH:mm}까지 랜덤 감상에서 제외했습니다."
                        : "기간 제외를 해제했습니다.";
                    break;
            }
        }
        if (request.Action == LaunchAction.OpenFile)
        {
            _ = StartViewingAsync(item.Id, null, null, direct: true);
            return;
        }

        ShowManager();
        var browser = (LibraryBrowserViewModel)LibraryBrowser.DataContext;
        browser.ResetFilters();
        await ReloadLibraryAsync(categoryId);
        if (Blocked) return;
        if (browser.VisibleItems.FirstOrDefault(row => row.Item.Id == item.Id) is { } selected)
        {
            LibraryBrowser.FileList.SelectedItem = selected;
            LibraryBrowser.FileList.ScrollIntoView(selected);
        }
        ShowLifecycleError($"‘{Path.GetFileName(item.Path)}’ {status ?? "파일을 선택했습니다."}");
    }
}
