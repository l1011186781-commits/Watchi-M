using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WatchiM.Models;
using WatchiM.Services;
using WatchiM.ViewModels;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;

namespace WatchiM.Views;

/// <summary>
/// Interaction logic for MainWindow.xaml (view switching, throttled resizing, Win32 WndProc hook, animations).
/// </summary>
public partial class MainWindow : Window
{
    private const int WM_ENTERSIZEMOVE = 0x0231;
    private const int WM_EXITSIZEMOVE = 0x0232;

    private readonly MainViewModel _viewModel;
    private readonly LibraryViewModel _libraryViewModel;
    private readonly DispatcherTimer _savePositionDebounce;
    private bool _isDraggingProgress;
    private double _scrubTargetSeconds;
    private bool _allowClose;
    private bool _isCaptionVisible;
    private bool _isControlZoneVisible;

    private System.Drawing.Point _resizeStartCursor;
    private double _resizeStartLeft;
    private double _resizeStartTop;
    private double _resizeStartWidth;
    private double _resizeStartHeight;
    private double _dpiScale = 1.0;
    private long _lastResizeApplyTicks;
    private bool _isInResizeOrMove;

    public double SavedLeft { get; private set; }
    public double SavedTop { get; private set; }

    public event EventHandler? HostLocationOrSizeChanged;
    public event EventHandler? PersistPositionRequested;

    public MainWindow(MainViewModel viewModel, LibraryViewModel libraryViewModel, ThemeService? themeService = null)
    {
        themeService?.AttachToElement(this);
        InitializeComponent();
        _viewModel = viewModel;
        _libraryViewModel = libraryViewModel;

        DataContext = _viewModel;
        LibraryViewControl.DataContext = _libraryViewModel;

        _savePositionDebounce = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(600)
        };
        _savePositionDebounce.Tick += (_, _) =>
        {
            _savePositionDebounce.Stop();
            PersistPositionRequested?.Invoke(this, EventArgs.Empty);
        };

        Loaded += (_, _) =>
        {
            CaptureNormalPosition(triggerSave: false);
            RefreshDwmGlassState();
            DwmGlassHelper.ApplyTopmost(this, _viewModel.IsTopmost);
        };

        Deactivated += (_, _) =>
        {
            if (_viewModel.IsTopmost && IsVisible)
            {
                DwmGlassHelper.ApplyTopmost(this, true);
            }
        };

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.MinimizeWindowRequested += (_, _) => WindowState = WindowState.Minimized;
        _viewModel.ToggleMaximizeRequested += (_, _) => ToggleMaximize();

        LibraryViewControl.DragWindowRequested += (_, _) => SafeDragMove();
        LibraryViewControl.MinimizeRequested += (_, _) => WindowState = WindowState.Minimized;
        LibraryViewControl.MaximizeRequested += (_, _) => ToggleMaximize();
        LibraryViewControl.CloseRequested += (_, _) => _viewModel.ExitApplicationCommand.Execute(null);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.AddHook(WndProc);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_ENTERSIZEMOVE:
                BeginResizeOrMoveThrottle();
                break;

            case WM_EXITSIZEMOVE:
                EndResizeOrMoveThrottle();
                break;
        }
        return IntPtr.Zero;
    }

    private void BeginResizeOrMoveThrottle()
    {
        if (_isInResizeOrMove)
            return;

        _isInResizeOrMove = true;
        _viewModel.SetTypographyScaleDeferred(true);
    }

    private void EndResizeOrMoveThrottle()
    {
        if (!_isInResizeOrMove)
            return;

        _isInResizeOrMove = false;
        _viewModel.SetTypographyScaleDeferred(false);
        CaptureNormalPosition(triggerSave: true);
        if (_viewModel.IsLibraryViewOpen && IsLoaded)
        {
            RefreshDwmGlassState();
        }
    }

    public void InitializeSavedPosition(double left, double top)
    {
        SavedLeft = left;
        SavedTop = top;
    }

    private void CaptureNormalPosition(bool triggerSave)
    {
        if (WindowState == WindowState.Normal && IsVisible && Left > -10000 && Top > -10000)
        {
            SavedLeft = Left;
            SavedTop = Top;
            if (triggerSave)
            {
                _savePositionDebounce.Stop();
                _savePositionDebounce.Start();
            }
        }
    }

    public void AllowShutdownClose()
    {
        _allowClose = true;
    }

    private void ToggleMaximize()
    {
        if (_viewModel.IsLibraryViewOpen)
        {
            if (WindowState == WindowState.Maximized)
            {
                WindowState = WindowState.Normal;
                SizeToContent = SizeToContent.WidthAndHeight;
            }
            else
            {
                SizeToContent = SizeToContent.Manual;
                WindowState = WindowState.Maximized;
            }
            Dispatcher.BeginInvoke(RefreshDwmGlassState, DispatcherPriority.Loaded);
        }
        else
        {
            double oldWidth = ActualWidth;
            double oldHeight = ActualHeight;

            _viewModel.PlayerScale = Math.Abs(_viewModel.PlayerScale - 1.35) < 0.08 ? 1.0 : 1.35;

            Dispatcher.BeginInvoke(() =>
            {
                if (WindowState == WindowState.Normal && oldWidth > 0 && oldHeight > 0)
                {
                    Left -= (ActualWidth - oldWidth) * 0.5;
                    Top -= (ActualHeight - oldHeight) * 0.5;
                }
            }, DispatcherPriority.Loaded);
        }
    }

    private void RefreshDwmGlassState()
    {
        if (!IsLoaded)
            return;

        if (!_viewModel.IsLibraryViewOpen)
        {
            DwmGlassHelper.UpdateWindowGlass(this, enableGlass: false, marginDip: 0, cornerRadiusDip: 0);
            return;
        }

        if (WindowState == WindowState.Maximized)
        {
            DwmGlassHelper.UpdateWindowGlass(this, enableGlass: true, marginDip: 0, cornerRadiusDip: 0);
        }
        else
        {
            DwmGlassHelper.UpdateWindowGlass(this, enableGlass: true, marginDip: 0, cornerRadiusDip: 20);
        }
    }

    private async void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.LyricChangeToken))
        {
            PlayLyricFloatAnimation();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsTopmost))
        {
            Topmost = _viewModel.IsTopmost;
            if (IsLoaded)
            {
                DwmGlassHelper.ApplyTopmost(this, _viewModel.IsTopmost);
            }
        }
        else if (e.PropertyName == nameof(MainViewModel.IsLibraryViewOpen))
        {
            if (_viewModel.IsLibraryViewOpen)
            {
                _ = Dispatcher.BeginInvoke(RefreshDwmGlassState, DispatcherPriority.Loaded);
                await _libraryViewModel.OnFirstEntryIfNeededAsync();
            }
            else
            {
                if (WindowState == WindowState.Maximized)
                {
                    WindowState = WindowState.Normal;
                    SizeToContent = SizeToContent.WidthAndHeight;
                }
                _ = Dispatcher.BeginInvoke(RefreshDwmGlassState, DispatcherPriority.Loaded);
            }
        }
    }

    private void OnLibraryHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _viewModel.IsLibraryMaximized = WindowState == WindowState.Maximized;
        if (_viewModel.IsLibraryMaximized)
        {
            _viewModel.MaximizedLibraryWidth = e.NewSize.Width;
            _viewModel.MaximizedLibraryHeight = e.NewSize.Height;
        }

        if (_viewModel.IsLibraryViewOpen && IsLoaded && !_isInResizeOrMove)
        {
            RefreshDwmGlassState();
        }
    }

    private void OnEdgeResizeStarted(object sender, DragStartedEventArgs e)
    {
        _resizeStartCursor = System.Windows.Forms.Control.MousePosition;
        _resizeStartLeft = Left;
        _resizeStartTop = Top;
        _resizeStartWidth = _viewModel.LibraryWidth;
        _resizeStartHeight = _viewModel.LibraryHeight;
        _lastResizeApplyTicks = 0;

        PresentationSource? source = PresentationSource.FromVisual(this);
        _dpiScale = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        if (_dpiScale <= 0) _dpiScale = 1.0;

        BeginResizeOrMoveThrottle();
    }

    private void OnEdgeResizeDelta(object sender, DragDeltaEventArgs e)
    {
        if (sender is not Thumb thumb || thumb.Tag is not string edge)
            return;

        // Throttle edge-drag layout recalculations to ~60Hz (16ms) instead of firing per raw mouse pixel
        long nowTicks = Stopwatch.GetTimestamp();
        if (_lastResizeApplyTicks != 0 &&
            (nowTicks - _lastResizeApplyTicks) * 1000.0 / Stopwatch.Frequency < 16.0)
        {
            return;
        }
        _lastResizeApplyTicks = nowTicks;

        ApplyEdgeResizeGeometry(edge);
    }

    private void OnEdgeResizeCompleted(object sender, DragCompletedEventArgs e)
    {
        if (sender is Thumb thumb && thumb.Tag is string edge)
        {
            // Flush exact final pointer position on release so resting geometry is 100% accurate
            ApplyEdgeResizeGeometry(edge);
        }
        EndResizeOrMoveThrottle();
    }

    private void ApplyEdgeResizeGeometry(string edge)
    {
        System.Drawing.Point current = System.Windows.Forms.Control.MousePosition;
        double dx = (current.X - _resizeStartCursor.X) / _dpiScale;
        double dy = (current.Y - _resizeStartCursor.Y) / _dpiScale;

        double newWidth = _resizeStartWidth;
        double newHeight = _resizeStartHeight;
        double newLeft = _resizeStartLeft;
        double newTop = _resizeStartTop;

        const double minW = 780;
        const double maxW = 1800;
        const double minH = 520;
        const double maxH = 1200;

        if (edge.Contains('R'))
        {
            newWidth = Math.Clamp(_resizeStartWidth + dx, minW, maxW);
        }
        else if (edge.Contains('L'))
        {
            newWidth = Math.Clamp(_resizeStartWidth - dx, minW, maxW);
            newLeft = _resizeStartLeft + (_resizeStartWidth - newWidth);
        }

        if (edge.Contains('B'))
        {
            newHeight = Math.Clamp(_resizeStartHeight + dy, minH, maxH);
        }
        else if (edge.Contains('T'))
        {
            newHeight = Math.Clamp(_resizeStartHeight - dy, minH, maxH);
            newTop = _resizeStartTop + (_resizeStartHeight - newHeight);
        }

        double roundedW = Math.Round(newWidth);
        double roundedH = Math.Round(newHeight);
        if (Math.Abs(_viewModel.LibraryWidth - roundedW) >= 1.0)
        {
            _viewModel.LibraryWidth = roundedW;
        }
        if (Math.Abs(_viewModel.LibraryHeight - roundedH) >= 1.0)
        {
            _viewModel.LibraryHeight = roundedH;
        }
        if (Math.Abs(Left - newLeft) >= 0.5)
        {
            Left = newLeft;
        }
        if (Math.Abs(Top - newTop) >= 0.5)
        {
            Top = newTop;
        }
    }

    private void PlayLyricFloatAnimation()
    {
        var slideAnim = new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var fadeAnim = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

        if (_viewModel.IsUltraTilt3DLyricsMode)
        {
            Lyrics3DFloatTransform.BeginAnimation(TranslateTransform.YProperty, slideAnim);
            Lyrics3DPanel.BeginAnimation(OpacityProperty, fadeAnim);
        }
        else if (_viewModel.IsClassicLyricsMode)
        {
            LyricsFloatTransform.BeginAnimation(TranslateTransform.YProperty, slideAnim);
            LyricsPanel.BeginAnimation(OpacityProperty, fadeAnim);
        }
    }

    private void OnVinylDragMoveRequested(object? sender, EventArgs e)
    {
        SafeDragMove();
    }

    private void OnVinylAlbumCoverClicked(object? sender, EventArgs e)
    {
        _viewModel.OpenMusicLibraryCommand.Execute(null);
    }

    private void OnVinylMouseWheel(object sender, MouseWheelEventArgs e)
    {
        double oldWidth = ActualWidth;
        double oldHeight = ActualHeight;

        _viewModel.AdjustPlayerScale(e.Delta > 0 ? 0.05 : -0.05);

        Dispatcher.BeginInvoke(() =>
        {
            if (WindowState == WindowState.Normal && oldWidth > 0 && oldHeight > 0)
            {
                Left -= (ActualWidth - oldWidth) * 0.5;
                Top -= (ActualHeight - oldHeight) * 0.5;
            }
        }, DispatcherPriority.Loaded);

        e.Handled = true;
    }

    private void SafeDragMove()
    {
        if (WindowState == WindowState.Maximized)
            return;

        try
        {
            DragMove();
        }
        catch
        {
            // Ignore if mouse button was released before DragMove started.
        }
    }

    private void OnPlayerAreaMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isCaptionVisible = true;
        AnimateReveal(CaptionButtonsBar, reveal: true, durationMs: 180, () => _isCaptionVisible);
    }

    private void OnPlayerAreaMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isCaptionVisible = false;
        AnimateReveal(CaptionButtonsBar, reveal: false, durationMs: 260, () => _isCaptionVisible);
    }

    private void OnControlZoneMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isControlZoneVisible = true;
        AnimateReveal(ControlButtonsPanel, reveal: true, durationMs: 180, () => _isControlZoneVisible);
    }

    private void OnControlZoneMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_viewModel.IsVolumePopupOpen || _isDraggingProgress)
            return;

        _isControlZoneVisible = false;
        AnimateReveal(ControlButtonsPanel, reveal: false, durationMs: 260, () => _isControlZoneVisible);
    }

    private void OnVolumePopupClosed(object? sender, EventArgs e)
    {
        if (!ControlHotZone.IsMouseOver)
        {
            _isControlZoneVisible = false;
            AnimateReveal(ControlButtonsPanel, reveal: false, durationMs: 260, () => _isControlZoneVisible);
        }
    }

    private static void AnimateReveal(UIElement target, bool reveal, int durationMs, Func<bool> isStillVisible)
    {
        if (reveal)
        {
            target.IsHitTestVisible = true;
        }

        var anim = new DoubleAnimation(reveal ? 1.0 : 0.0, TimeSpan.FromMilliseconds(durationMs))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        anim.Completed += (_, _) =>
        {
            if (!isStillVisible())
            {
                target.IsHitTestVisible = false;
            }
        };
        target.BeginAnimation(OpacityProperty, anim);
    }

    private void OnProgressMouseDown(object sender, MouseButtonEventArgs e)
    {
        _isDraggingProgress = true;
        _viewModel.BeginScrub();
        ProgressScrubBar.CaptureMouse();
        UpdateProgressFromMouse(e.GetPosition(ProgressScrubBar));
        e.Handled = true;
    }

    private void OnProgressMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingProgress && e.LeftButton == MouseButtonState.Pressed)
        {
            UpdateProgressFromMouse(e.GetPosition(ProgressScrubBar));
        }
    }

    private void OnProgressMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_isDraggingProgress)
        {
            UpdateProgressFromMouse(e.GetPosition(ProgressScrubBar));
            e.Handled = true;
            CompleteProgressScrub();
        }
    }

    private void OnProgressLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_isDraggingProgress)
        {
            CompleteProgressScrub();
        }
    }

    private void UpdateProgressFromMouse(System.Windows.Point pt)
    {
        double w = ProgressScrubBar.ActualWidth;
        if (w <= 0)
            return;

        double ratio = Math.Clamp(pt.X / w, 0.0, 1.0);
        double maxSec = Math.Max(_viewModel.DurationSeconds, ProgressSlider.Maximum);
        _scrubTargetSeconds = ratio * maxSec;
        _viewModel.UpdateScrubPreview(_scrubTargetSeconds);
    }

    private void CompleteProgressScrub()
    {
        if (!_isDraggingProgress)
            return;

        _isDraggingProgress = false;
        if (ProgressScrubBar.IsMouseCaptured)
        {
            ProgressScrubBar.ReleaseMouseCapture();
        }
        _viewModel.EndScrub(_scrubTargetSeconds);

        if (!ControlHotZone.IsMouseOver && !_viewModel.IsVolumePopupOpen)
        {
            _isControlZoneVisible = false;
            AnimateReveal(ControlButtonsPanel, reveal: false, durationMs: 260, () => _isControlZoneVisible);
        }
    }

    private void OnPrev2LyricClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.Prev2Lyric is LyricLine line)
        {
            _viewModel.JumpToLyricCommand.Execute(line);
        }
    }

    private void OnPreviousLyricClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.PreviousLyric is LyricLine line)
        {
            _viewModel.JumpToLyricCommand.Execute(line);
        }
    }

    private void OnCurrentLyricClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.CurrentLyric is LyricLine line)
        {
            _viewModel.JumpToLyricCommand.Execute(line);
        }
    }

    private void OnNextLyricClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.NextLyric is LyricLine line)
        {
            _viewModel.JumpToLyricCommand.Execute(line);
        }
    }

    private void OnNext2LyricClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.Next2Lyric is LyricLine line)
        {
            _viewModel.JumpToLyricCommand.Execute(line);
        }
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            _viewModel.ImportAndPlayPaths(paths, autoPlay: true);
        }
    }

    private void OnWindowLocationChanged(object? sender, EventArgs e)
    {
        CaptureNormalPosition(triggerSave: IsLoaded);
        HostLocationOrSizeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            _viewModel.ExitApplicationCommand.Execute(null);
        }
    }
}
