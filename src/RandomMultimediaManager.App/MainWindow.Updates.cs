using System.IO;
using System.Windows;
using RandomMultimediaManager.App.Lifecycle;
using RandomMultimediaManager.App.Updates;

namespace RandomMultimediaManager.App;

public partial class MainWindow
{
    private IUpdateService? updates;
    private CancellationTokenSource? updateRequest;
    private UpdateOffer? offeredUpdate;
    private string? installerPath;

    private bool CanShowUpdates => CanStartFolder && IsVisible && Lifecycle?.State == LifecycleState.Visible &&
        recovery.IsCompleted;

    internal void ConfigureUpdates(IUpdateService service, UpdatePreferences preferences)
    {
        updates = service;
        CheckOnStartup.IsChecked = preferences.Enabled;
        CheckOnStartup.Click += (_, _) =>
        {
            try { preferences.Enabled = CheckOnStartup.IsChecked; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                CheckOnStartup.IsChecked = preferences.Enabled;
                CancelUpdate();
                ShowUpdate("업데이트 설정을 저장하지 못했습니다.", "앱 데이터 폴더에 쓰기 권한이 있는지 확인하세요.");
                return;
            }
            if (!CheckOnStartup.IsChecked && UpdatePanel.Visibility == Visibility.Collapsed) CancelUpdate();
        };
        // A fast download must not turn the second click of a double-click into consent to run the installer.
        UpdateAction.PreviewMouseDown += (_, e) => { if (e.ClickCount > 1) e.Handled = true; };
        Tools.ContextMenu.Opened += (_, _) => RefreshUpdateMenu();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelUpdate(); };
        Loaded += OnManagerLoaded;

        async void OnManagerLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnManagerLoaded;
            RefreshUpdateMenu();
            if (CheckOnStartup.IsChecked && CanShowUpdates) await RequestUpdateAsync(automatic: true);
        }
    }

    private void RefreshUpdateMenu()
    {
        bool available = CanShowUpdates && (updateRequest is null || UpdatePanel.Visibility == Visibility.Collapsed);
        CheckUpdates.IsEnabled = CheckOnStartup.IsEnabled = available;
    }

    private async void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (updates is null || !CanShowUpdates) return;
        if (updateRequest is null)
        {
            CancelUpdate();
            await RequestUpdateAsync();
        }
        else if (UpdatePanel.Visibility == Visibility.Collapsed)
        {
            // A manual check can show the result of the pending startup check.
            ShowUpdate("GitHub에서 새 버전을 확인하고 있습니다…", busy: true);
            RefreshUpdateMenu();
        }
    }

    private async Task RequestUpdateAsync(bool automatic = false, UpdateOffer? download = null)
    {
        using var request = new CancellationTokenSource();
        updateRequest = request;
        if (download is not null)
            ShowUpdate($"{download.Tag} 설치 파일을 받고 있습니다…", busy: true, downloading: true);
        else if (!automatic)
            ShowUpdate("GitHub에서 새 버전을 확인하고 있습니다…", busy: true);
        RefreshUpdateMenu();
        try
        {
            if (download is not null)
            {
                var progress = new Progress<int>(percent =>
                {
                    if (updateRequest == request) DownloadProgress.Value = Math.Clamp(percent, 0, 100);
                });
                string path = await updates!.DownloadAsync(download, progress, request.Token);
                if (updateRequest != request || !CanShowUpdates)
                {
                    updates.DiscardInstaller(download, path);
                    return;
                }
                ShowUpdate($"{download.Tag} 설치 파일을 확인했습니다.",
                    "설치 프로그램을 실행한 뒤 이 창에서 ‘종료’를 눌러 주세요. 창을 닫으면 트레이에 남습니다.", download, path);
                return;
            }

            var offer = await updates!.CheckAsync(request.Token);
            if (updateRequest != request || !CanShowUpdates) return;
            if (offer is not null)
                ShowUpdate($"새 버전 {offer.Tag}  ·  현재 버전 {ProductRelease.Tag}",
                    offer.CanInstall ? $"Windows용 설치 파일  ·  {offer.Bytes / 1048576d:N1} MB"
                                     : "소스만 공개되었거나 설치 파일을 검증할 수 없어 앱에서 업데이트할 수 없습니다.", offer);
            else if (UpdatePanel.Visibility == Visibility.Visible)
                ShowUpdate($"최신 버전({ProductRelease.Tag})을 사용하고 있습니다.");
        }
        catch (Exception)
        {
            if (updateRequest == request && CanShowUpdates && UpdatePanel.Visibility == Visibility.Visible)
                ShowUpdate(download is null ? "GitHub에서 새 버전을 확인하지 못했습니다."
                                            : "설치 파일을 받거나 검증하지 못했습니다.",
                    "잠시 후 도구에서 업데이트를 다시 확인하세요.");
        }
        finally
        {
            if (updateRequest == request)
            {
                updateRequest = null;
                if (!CanShowUpdates) CancelUpdate();
                RefreshUpdateMenu();
            }
        }
    }

    private async void AcceptUpdate(object sender, RoutedEventArgs e)
    {
        if (updates is null || updateRequest is not null || !CanShowUpdates ||
            offeredUpdate is not { CanInstall: true } offer) return;
        if (installerPath is not { } path)
        {
            await RequestUpdateAsync(download: offer);
            return;
        }
        try
        {
            updates.StartInstaller(offer, path);
            ShowUpdate("설치 프로그램을 실행했습니다.", "이 창 오른쪽 위의 ‘종료’를 누른 뒤 설치 안내를 따르세요.");
        }
        catch (Exception)
        {
            ShowUpdate("설치 파일을 확인하거나 실행하지 못했습니다.", "도구에서 업데이트를 다시 확인하세요.");
        }
    }

    private void ShowUpdate(string status, string? detail = null, UpdateOffer? offer = null, string? path = null,
        bool busy = false, bool downloading = false)
    {
        offeredUpdate = offer;
        installerPath = path;
        UpdateStatus.Text = status;
        UpdateDetail.Text = detail;
        UpdateDetail.Visibility = detail is null ? Visibility.Collapsed : Visibility.Visible;
        DownloadProgress.Value = 0;
        DownloadProgress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
        ReleaseNotes.Text = path is null ? offer?.Notes : null;
        ReleaseChanges.IsChecked = false;
        ReleaseChanges.Visibility = string.IsNullOrWhiteSpace(ReleaseNotes.Text) ? Visibility.Collapsed : Visibility.Visible;
        UpdateAction.Content = path is null ? "설치 파일 받기" : "설치 프로그램 실행";
        UpdateAction.Visibility = offer?.CanInstall == true ? Visibility.Visible : Visibility.Collapsed;
        DismissUpdate.Content = busy ? "취소" : "닫기";
        UpdatePanel.Visibility = Visibility.Visible;
    }

    private void DismissUpdatePanel(object sender, RoutedEventArgs e)
    {
        CancelUpdate();
        RefreshUpdateMenu();
        Tools.Focus();
    }

    internal void CancelUpdate()
    {
        if (updates is null) return;
        var request = updateRequest;
        updateRequest = null;
        request?.Cancel();
        if (offeredUpdate is not null && installerPath is not null)
            updates.DiscardInstaller(offeredUpdate, installerPath);
        offeredUpdate = null;
        installerPath = null;
        UpdatePanel.Visibility = Visibility.Collapsed;
    }
}
