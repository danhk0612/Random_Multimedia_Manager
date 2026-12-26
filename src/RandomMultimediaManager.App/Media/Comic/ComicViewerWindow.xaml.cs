using Microsoft.Win32;
using RandomMultimediaManager.Core;
using SkiaSharp;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RandomMultimediaManager.App.Media.Comic;

public partial class ComicViewerWindow : Window
{
    private readonly ComicViewerViewModel _viewModel = new();
    private readonly DispatcherTimer _resizeRenderTimer;
    private CancellationTokenSource? _operation;
    private Point? _dragStart;
    private double _dragPanX;
    private double _dragPanY;
    private bool _closing, allowClose;
    private Task openingTask = Task.CompletedTask;
    private Task? shutdown;
    private readonly HashSet<Task> pageOperations = [];
    public Task WhenIdleAsync() => Task.WhenAll(pageOperations.ToArray());
    private async Task Track(Func<Task> action)
    {
        if (_closing) return;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = completion.Task;
        pageOperations.Add(task);
        try { await action(); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally { pageOperations.Remove(task); completion.SetResult(); }
    }
    private WriteableBitmap? _surface;
    private byte[]? _pixelBuffer;

    public ComicViewerWindow()
    {
        _resizeRenderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(40)
        };
        _resizeRenderTimer.Tick += (_, _) =>
        {
            _resizeRenderTimer.Stop();
            RenderCanvas();
        };

        InitializeComponent();
        UpdateUi();
    }

    public Task OpenAsync(string path, PlaybackProgress? progress = null)
    {
        if (_closing) return Task.CompletedTask;
        return openingTask = OpenCoreAsync(path, progress);
    }
    private async Task OpenCoreAsync(string path, PlaybackProgress? progress)
    {
        CancellationTokenSource next = new();
        CancellationTokenSource? previous = Interlocked.Exchange(ref _operation, next);
        previous?.Cancel();
        previous?.Dispose();

        StatusText.Text = "준비 중...";
        try
        {
            ComicPrepareResult result = await _viewModel.PrepareAsync(path, progress, next.Token);
            if (next.IsCancellationRequested)
                return;
            if (result.Status != ComicPrepareStatus.Ready || result.Comic is null)
            {
                StatusText.Text = result.Status == ComicPrepareStatus.Cancelled
                    ? "준비 취소"
                    : $"열기 실패: {result.Error ?? result.Status.ToString()}";
                return;
            }

            _viewModel.Activate(result.Comic, progress);
            await EnsureVisiblePagesAsync(next.Token);
            StatusText.Text = System.IO.Path.GetFileName(path);
            UpdateUi();
            RenderCanvas();
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "준비 취소";
        }
    }

    // T11 embeds the existing renderer without opening another file or window.
    public FrameworkElement TakeSessionContent(PreparedComic comic, PlaybackProgress? progress)
    {
        OpenButton.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(Toolbar, Dock.Bottom);
        StatusText.Text = string.Empty;
        _viewModel.Activate(comic, progress);
        var content = (FrameworkElement)Content;
        Content = null;
        content.KeyDown += OnKeyDown;
        content.Loaded += (_, _) => { UpdateUi(); RenderCanvas(); };
        return content;
    }

    public void ReleaseSessionContent() => Close();

    public PlaybackProgress GetProgress() => _viewModel.GetProgress();

    private async void OpenFile(object sender, RoutedEventArgs e) => await Track(async () =>
    {
        var dialog = new OpenFileDialog
        {
            Filter = "만화 압축 (*.zip;*.cbz)|*.zip;*.cbz|모든 파일 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) == true && !_closing && IsEnabled)
            await OpenAsync(dialog.FileName);
    });

    private async void PreviousPage(object sender, RoutedEventArgs e) => await MovePageAsync(-1);
    private async void NextPage(object sender, RoutedEventArgs e) => await MovePageAsync(1);

    public Task MovePageAsync(int delta) => Track(() => MoveAsync(delta));

    private void ZoomOut(object sender, RoutedEventArgs e) => AdjustZoomFromShortcut(-1);
    private void ZoomIn(object sender, RoutedEventArgs e) => AdjustZoomFromShortcut(1);

    public void AdjustZoomFromShortcut(int direction)
    {
        if (!_viewModel.IsReady || direction == 0) return;
        _viewModel.AdjustZoom(direction > 0 ? 120 : -120);
        UpdateUi();
        RenderCanvas();
    }

    public void FitWindowFromShortcut()
    {
        var fitWindowItem = FitModeBox.Items.Cast<ComboBoxItem>()
            .Single(item => Equals(item.Tag?.ToString(), nameof(ComicFitMode.FitWindow)));
        if (ReferenceEquals(FitModeBox.SelectedItem, fitWindowItem)) ApplyFitMode(ComicFitMode.FitWindow);
        else FitModeBox.SelectedItem = fitWindowItem;
    }

    public void SetFullscreenControlsVisible(bool visible)
    {
        Toolbar.Visibility = StatusBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task MoveAsync(int delta)
    {
        if (!_viewModel.IsReady)
            return;
        CancellationToken token = _operation?.Token ?? CancellationToken.None;
        if (await _viewModel.MoveAsync(delta, token))
        {
            await EnsureVisiblePagesAsync(token);
            UpdateUi();
            RenderCanvas();
        }
    }

    private async Task EnsureVisiblePagesAsync(CancellationToken cancellationToken)
    {
        if (!_viewModel.IsReady)
            return;
        await _viewModel.EnsurePageAsync(_viewModel.CurrentPageIndex, cancellationToken);
        if (_viewModel.DisplayMode == ComicDisplayMode.TwoPage)
        {
            int second = _viewModel.GetSecondPageIndex();
            if (second >= 0)
                await _viewModel.EnsurePageAsync(second, cancellationToken);
        }
        else if (_viewModel.DisplayMode == ComicDisplayMode.VerticalScroll)
        {
            int previous = _viewModel.CurrentPageIndex - 1;
            int next = _viewModel.CurrentPageIndex + 1;
            if (previous >= 0)
                await _viewModel.EnsurePageAsync(previous, cancellationToken);
            if (next < _viewModel.PageCount)
                await _viewModel.EnsurePageAsync(next, cancellationToken);
        }
    }

    private async void DisplayModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DisplayModeBox.SelectedItem is ComboBoxItem item && Enum.TryParse(item.Tag?.ToString(), out ComicDisplayMode mode))
        {
            _viewModel.DisplayMode = mode;
            if (_viewModel.IsReady)
                await Track(() => EnsureVisiblePagesAsync(_operation?.Token ?? CancellationToken.None));
            UpdateUi();
            RenderCanvas();
        }
    }

    private void DirectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DirectionBox.SelectedItem is ComboBoxItem item && Enum.TryParse(item.Tag?.ToString(), out ComicReadingDirection direction))
        {
            _viewModel.ReadingDirection = direction;
            RenderCanvas();
        }
    }

    private void FitModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (FitModeBox.SelectedItem is ComboBoxItem item && Enum.TryParse(item.Tag?.ToString(), out ComicFitMode mode))
            ApplyFitMode(mode);
    }

    private void ApplyFitMode(ComicFitMode mode)
    {
        _viewModel.SetFitMode(mode);
        UpdateUi();
        RenderCanvas();
    }

    private void ViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_viewModel.IsReady)
            return;
        _resizeRenderTimer.Stop();
        _resizeRenderTimer.Start();
    }

    private async void ViewerMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_viewModel.IsReady)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            AdjustZoomFromShortcut(Math.Sign(e.Delta));
            e.Handled = true;
            return;
        }

        if (_viewModel.DisplayMode == ComicDisplayMode.VerticalScroll)
        {
            await Track(() => _viewModel.ScrollVerticalAsync(e.Delta > 0 ? -0.12 : 0.12, _operation?.Token ?? CancellationToken.None));
            await Track(() => EnsureVisiblePagesAsync(_operation?.Token ?? CancellationToken.None));
            UpdateUi();
            RenderCanvas();
        }
        else
        {
            await Track(() => MoveAsync(e.Delta > 0 ? -1 : 1));
        }
        e.Handled = true;
    }

    private void ViewerMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_viewModel.IsReady)
            return;
        _dragStart = e.GetPosition(ViewerHost);
        _dragPanX = _viewModel.PanX;
        _dragPanY = _viewModel.PanY;
        ViewerHost.CaptureMouse();
    }

    private void ViewerMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not Point start || e.LeftButton != MouseButtonState.Pressed)
            return;
        Point current = e.GetPosition(ViewerHost);
        _viewModel.PanX = _dragPanX + current.X - start.X;
        _viewModel.PanY = _dragPanY + current.Y - start.Y;
        RenderCanvas();
    }

    private void ViewerMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        ViewerHost.ReleaseMouseCapture();
    }

    private async void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Right)
        {
            await Track(() => MoveAsync(_viewModel.ReadingDirection == ComicReadingDirection.LeftToRight ? 1 : -1));
            e.Handled = true;
        }
        else if (e.Key == Key.Left)
        {
            await Track(() => MoveAsync(_viewModel.ReadingDirection == ComicReadingDirection.LeftToRight ? -1 : 1));
            e.Handled = true;
        }
    }

    private void RenderCanvas()
    {
        if (Canvas is null || ViewerHost is null || ViewerHost.ActualWidth <= 0 || ViewerHost.ActualHeight <= 0)
            return;

        if (!_viewModel.IsReady)
        {
            Canvas.Source = null;
            return;
        }

        DpiScale dpi = VisualTreeHelper.GetDpi(ViewerHost);
        int width = Math.Max(1, (int)Math.Ceiling(ViewerHost.ActualWidth * dpi.DpiScaleX));
        int height = Math.Max(1, (int)Math.Ceiling(ViewerHost.ActualHeight * dpi.DpiScaleY));
        using var frame = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(frame);
        canvas.Clear(new SKColor(22, 22, 22));

        if (_viewModel.DisplayMode == ComicDisplayMode.SinglePage)
            DrawSingle(canvas, width, height);
        else if (_viewModel.DisplayMode == ComicDisplayMode.TwoPage)
            DrawSpread(canvas, width, height);
        else
            DrawVertical(canvas, width, height);

        canvas.Flush();

        int bufferSize = checked(frame.RowBytes * frame.Height);
        if (_pixelBuffer is null || _pixelBuffer.Length != bufferSize)
            _pixelBuffer = new byte[bufferSize];
        Marshal.Copy(frame.GetPixels(), _pixelBuffer, 0, bufferSize);

        if (_surface is null ||
            _surface.PixelWidth != width ||
            _surface.PixelHeight != height ||
            Math.Abs(_surface.DpiX - 96 * dpi.DpiScaleX) > 0.01 ||
            Math.Abs(_surface.DpiY - 96 * dpi.DpiScaleY) > 0.01)
        {
            _surface = new WriteableBitmap(
                width,
                height,
                96 * dpi.DpiScaleX,
                96 * dpi.DpiScaleY,
                PixelFormats.Bgra32,
                null);
            Canvas.Source = _surface;
        }
        else if (!ReferenceEquals(Canvas.Source, _surface))
        {
            Canvas.Source = _surface;
        }

        _surface.WritePixels(
            new Int32Rect(0, 0, width, height),
            _pixelBuffer,
            frame.RowBytes,
            0);
    }

    private static SKSamplingOptions CreateHighQualitySampling()
        => new(new SKCubicResampler(1f / 3f, 1f / 3f));

    private void DrawSingle(SKCanvas canvas, int width, int height)
    {
        SKBitmap? bitmap = _viewModel.GetPage(_viewModel.CurrentPageIndex);
        if (bitmap is null)
            return;
        SKRect rect = CalculateDestination(bitmap, 0, 0, width, height);
        canvas.DrawBitmap(bitmap, rect, CreateHighQualitySampling());
    }

    private void DrawSpread(SKCanvas canvas, int width, int height)
    {
        (int leftIndex, int rightIndex) = _viewModel.GetSpreadOrder();
        float half = width / 2f;
        if (leftIndex >= 0 && _viewModel.GetPage(leftIndex) is SKBitmap left)
        {
            SKRect rect = CalculateDestination(left, 0, 0, half, height);
            canvas.DrawBitmap(left, rect, CreateHighQualitySampling());
        }
        if (rightIndex >= 0 && _viewModel.GetPage(rightIndex) is SKBitmap right)
        {
            SKRect rect = CalculateDestination(right, half, 0, half, height);
            canvas.DrawBitmap(right, rect, CreateHighQualitySampling());
        }
    }

    private void DrawVertical(SKCanvas canvas, int width, int height)
    {
        int current = _viewModel.CurrentPageIndex;
        float anchorY = (float)(-_viewModel.CurrentPageOffset * height);
        DrawVerticalPage(canvas, current, width, height, anchorY);
        if (current > 0)
            DrawVerticalPage(canvas, current - 1, width, height, anchorY - height);
        if (current + 1 < _viewModel.PageCount)
            DrawVerticalPage(canvas, current + 1, width, height, anchorY + height);
    }

    private void DrawVerticalPage(SKCanvas canvas, int index, int width, int height, float y)
    {
        SKBitmap? bitmap = _viewModel.GetPage(index);
        if (bitmap is null)
            return;
        SKRect rect = CalculateDestination(bitmap, 0, y, width, height);
        canvas.DrawBitmap(bitmap, rect, CreateHighQualitySampling());
    }

    private SKRect CalculateDestination(SKBitmap bitmap, float regionX, float regionY, float regionWidth, float regionHeight)
    {
        double scale = _viewModel.FitMode switch
        {
            ComicFitMode.Original => 1.0,
            ComicFitMode.FitWidth => regionWidth / bitmap.Width,
            ComicFitMode.FitHeight => regionHeight / bitmap.Height,
            ComicFitMode.Custom => _viewModel.Zoom,
            _ => Math.Min(regionWidth / bitmap.Width, regionHeight / bitmap.Height)
        };
        if (_viewModel.FitMode != ComicFitMode.Custom)
            scale *= _viewModel.Zoom;

        float drawWidth = (float)(bitmap.Width * scale);
        float drawHeight = (float)(bitmap.Height * scale);
        float x = regionX + (regionWidth - drawWidth) / 2f + (float)(_viewModel.PanX * VisualTreeHelper.GetDpi(ViewerHost).DpiScaleX);
        float y = regionY + (regionHeight - drawHeight) / 2f + (float)(_viewModel.PanY * VisualTreeHelper.GetDpi(ViewerHost).DpiScaleY);
        return new SKRect(x, y, x + drawWidth, y + drawHeight);
    }

    private void UpdateUi()
    {
        if (PageText is null || ZoomText is null)
            return;
        PageText.Text = _viewModel.PageCount == 0
            ? "0 / 0"
            : $"{_viewModel.CurrentPageIndex + 1} / {_viewModel.PageCount}";
        // No preset is active while zoomed. Selecting the previous preset must fire SelectionChanged again.
        if (_viewModel.FitMode == ComicFitMode.Custom)
        {
            FitModeBox.SelectedIndex = -1;
            ZoomText.Text = $"{_viewModel.Zoom * 100:0}%";
        }
        else ZoomText.Text = string.Empty;
    }

    public Task ShutdownAsync() => shutdown ??= ShutdownCoreAsync();
    private async Task ShutdownCoreAsync()
    {
        _closing = true;
        if (Content is UIElement content) content.IsEnabled = false;
        _resizeRenderTimer.Stop();
        _operation?.Cancel();
        await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.Background);
        try { await openingTask; await WhenIdleAsync(); }
        catch (OperationCanceledException) { }
        _operation?.Dispose(); _operation = null;
        await _viewModel.DisposeAsync();
        _surface = null; _pixelBuffer = null; Canvas.Source = null;
        allowClose = true;
        Close();
    }
    protected override async void OnClosing(CancelEventArgs e)
    {
        if (allowClose) { base.OnClosing(e); return; }
        e.Cancel = true;
        base.OnClosing(e);
        try { await ShutdownAsync(); }
        catch (Exception ex) { StatusText.Text = "종료 중 리소스 해제 실패: " + ex.Message; }
    }
}
