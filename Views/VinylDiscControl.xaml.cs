using System.Buffers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WatchiM.Models;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace WatchiM.Views;

/// <summary>
/// Minimalist glowing vinyl disc control with physics-driven rotation and dual-layer cover crossfade.
/// </summary>
public partial class VinylDiscControl : UserControl
{
    public event EventHandler? DragMoveRequested;
    public event EventHandler? AlbumCoverClicked;

    private Point _pressPoint;
    private bool _pressedOnCover;
    private bool _dragInitiated;
    private bool _isPointerDown;
    public static readonly DependencyProperty IsSpinningProperty =
        DependencyProperty.Register(
            nameof(IsSpinning),
            typeof(bool),
            typeof(VinylDiscControl),
            new PropertyMetadata(false, OnSpinningChanged));

    public static readonly DependencyProperty SecondsPerRevolutionProperty =
        DependencyProperty.Register(
            nameof(SecondsPerRevolution),
            typeof(double),
            typeof(VinylDiscControl),
            new PropertyMetadata(8.0));

    public static readonly DependencyProperty CoverImageProperty =
        DependencyProperty.Register(
            nameof(CoverImage),
            typeof(ImageSource),
            typeof(VinylDiscControl),
            new PropertyMetadata(null, OnCoverImageChanged));

    public static readonly DependencyProperty SpindleModeProperty =
        DependencyProperty.Register(
            nameof(SpindleMode),
            typeof(VinylSpindleMode),
            typeof(VinylDiscControl),
            new PropertyMetadata(VinylSpindleMode.FrostedCap, OnSpindleSettingsChanged));

    public static readonly DependencyProperty IsSmartAvoidanceEnabledProperty =
        DependencyProperty.Register(
            nameof(IsSmartAvoidanceEnabled),
            typeof(bool),
            typeof(VinylDiscControl),
            new PropertyMetadata(true, OnSpindleSettingsChanged));

    private bool _isRenderingHooked;
    private long _lastTimestamp;
    private double _currentVelocityDegPerSec;
    private double _currentAngle;
    private bool _isLayerAActive;
    private bool _isCenterComplex;

    public bool IsSpinning
    {
        get => (bool)GetValue(IsSpinningProperty);
        set => SetValue(IsSpinningProperty, value);
    }

    public double SecondsPerRevolution
    {
        get => (double)GetValue(SecondsPerRevolutionProperty);
        set => SetValue(SecondsPerRevolutionProperty, value);
    }

    public ImageSource? CoverImage
    {
        get => (ImageSource?)GetValue(CoverImageProperty);
        set => SetValue(CoverImageProperty, value);
    }

    public VinylSpindleMode SpindleMode
    {
        get => (VinylSpindleMode)GetValue(SpindleModeProperty);
        set => SetValue(SpindleModeProperty, value);
    }

    public bool IsSmartAvoidanceEnabled
    {
        get => (bool)GetValue(IsSmartAvoidanceEnabledProperty);
        set => SetValue(IsSmartAvoidanceEnabledProperty, value);
    }

    public VinylDiscControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PreviewMouseLeftButtonDown += OnDiscMouseDown;
        PreviewMouseMove += OnDiscMouseMove;
        PreviewMouseLeftButtonUp += OnDiscMouseUp;
    }

    private void OnDiscMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = e.GetPosition(this);
        _pressedOnCover = IsPointInsideAlbumCover(_pressPoint);
        _dragInitiated = false;
        _isPointerDown = true;
    }

    private void OnDiscMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isPointerDown || _dragInitiated || e.LeftButton != MouseButtonState.Pressed)
            return;

        Point current = e.GetPosition(this);
        if (Math.Abs(current.X - _pressPoint.X) > 4.0 || Math.Abs(current.Y - _pressPoint.Y) > 4.0)
        {
            _dragInitiated = true;
            _isPointerDown = false;
            DragMoveRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnDiscMouseUp(object sender, MouseButtonEventArgs e)
    {
        bool shouldTriggerClick = _isPointerDown && !_dragInitiated && _pressedOnCover;
        _isPointerDown = false;
        _dragInitiated = false;

        if (shouldTriggerClick)
        {
            AlbumCoverClicked?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private bool IsPointInsideAlbumCover(Point pt)
    {
        double dx = pt.X - (Width * 0.5);
        double dy = pt.Y - (Height * 0.5);
        return (dx * dx + dy * dy) <= (74.0 * 74.0);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BuildVinylGrooves();
        if (IsSpinning || _currentVelocityDegPerSec > 0.05)
        {
            StartRenderLoop();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopRenderLoop();
    }

    private void BuildVinylGrooves()
    {
        if (GroovesCanvas.Children.Count > 0)
            return;

        const double center = 107.0;
        var grooveLight = new SolidColorBrush(Color.FromArgb(26, 200, 222, 255));
        var grooveDark = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0));
        grooveLight.Freeze();
        grooveDark.Freeze();

        // Concentric vinyl micro-grooves between radius 76.5 and 103.5 around the enlarged 148px cover.
        for (double r = 76.5; r <= 103.5; r += 2.0)
        {
            Brush stroke = ((int)(r * 10) % 2 == 0) ? grooveLight : grooveDark;
            var ring = new Ellipse
            {
                Width = r * 2,
                Height = r * 2,
                Stroke = stroke,
                StrokeThickness = 0.65,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(ring, center - r);
            Canvas.SetTop(ring, center - r);
            GroovesCanvas.Children.Add(ring);
        }
    }

    private static void OnSpinningChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VinylDiscControl control)
        {
            control.StartRenderLoop();
        }
    }

    private static void OnCoverImageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VinylDiscControl control)
        {
            var newCover = e.NewValue as ImageSource;
            control._isCenterComplex = IsCenterRegionComplex(newCover);
            control.UpdateDarkCoverLiftRing(newCover);
            control.UpdateSpindleAppearance();
            control.CrossfadeCover(newCover);
        }
    }

    private static void OnSpindleSettingsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is VinylDiscControl control)
        {
            control.UpdateSpindleAppearance();
        }
    }

    private void UpdateSpindleAppearance()
    {
        if (SpindleMode == VinylSpindleMode.Hidden)
        {
            SpindleRoot.Visibility = Visibility.Collapsed;
            return;
        }

        SpindleRoot.Visibility = Visibility.Visible;
        FrostedCapVisual.Visibility = SpindleMode == VinylSpindleMode.FrostedCap ? Visibility.Visible : Visibility.Collapsed;
        SubtleHoleVisual.Visibility = SpindleMode == VinylSpindleMode.SubtleHole ? Visibility.Visible : Visibility.Collapsed;

        bool applyAvoidance = IsSmartAvoidanceEnabled && _isCenterComplex;
        double targetScale = applyAvoidance ? 0.70 : 1.0;
        double targetOpacity = applyAvoidance ? 0.78 : 1.0;
        double veilOpacity = applyAvoidance ? 1.0 : 0.0;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        SpindleAvoidanceScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        SpindleAvoidanceScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        SpindleRoot.BeginAnimation(OpacityProperty, new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
        SpindleAvoidanceVeil.BeginAnimation(OpacityProperty, new DoubleAnimation(veilOpacity, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }

    /// <summary>
    /// Detects high visual detail / facial or typographic complexity in the center 10% of the cover art.
    /// </summary>
    private static bool IsCenterRegionComplex(ImageSource? source)
    {
        if (source is not BitmapSource bmp || bmp.PixelWidth < 16 || bmp.PixelHeight < 16)
            return false;

        try
        {
            BitmapSource bgra = bmp.Format == PixelFormats.Bgra32
                ? bmp
                : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);

            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int x0 = Math.Max(0, (int)(w * 0.45));
            int x1 = Math.Min(w - 1, (int)(w * 0.55));
            int y0 = Math.Max(0, (int)(h * 0.45));
            int y1 = Math.Min(h - 1, (int)(h * 0.55));
            int rw = Math.Max(1, x1 - x0 + 1);
            int rh = Math.Max(1, y1 - y0 + 1);

            int stride = rw * 4;
            int neededBytes = stride * rh;
            byte[] pixels = ArrayPool<byte>.Shared.Rent(neededBytes);
            try
            {
                bgra.CopyPixels(new Int32Rect(x0, y0, rw, rh), pixels, stride, 0);

                double lumSum = 0;
                double lumSqSum = 0;
                double gradSum = 0;
                int count = 0;
                int gradCount = 0;

                int stepX = Math.Max(1, rw / 16);
                int stepY = Math.Max(1, rh / 16);

                for (int y = 0; y < rh; y += stepY)
                {
                    for (int x = 0; x < rw; x += stepX)
                    {
                        int idx = y * stride + x * 4;
                        double lum = 0.114 * pixels[idx] + 0.587 * pixels[idx + 1] + 0.299 * pixels[idx + 2];
                        lumSum += lum;
                        lumSqSum += lum * lum;
                        count++;

                        if (x + stepX < rw)
                        {
                            int nIdx = y * stride + (x + stepX) * 4;
                            double nLum = 0.114 * pixels[nIdx] + 0.587 * pixels[nIdx + 1] + 0.299 * pixels[nIdx + 2];
                            gradSum += Math.Abs(lum - nLum);
                            gradCount++;
                        }
                        if (y + stepY < rh)
                        {
                            int dIdx = (y + stepY) * stride + x * 4;
                            double dLum = 0.114 * pixels[dIdx] + 0.587 * pixels[dIdx + 1] + 0.299 * pixels[dIdx + 2];
                            gradSum += Math.Abs(lum - dLum);
                            gradCount++;
                        }
                    }
                }

                if (count == 0)
                    return false;

                double mean = lumSum / count;
                double variance = Math.Max(0, (lumSqSum / count) - (mean * mean));
                double stdDev = Math.Sqrt(variance);
                double avgGradient = gradCount > 0 ? gradSum / gradCount : 0;

                // High luminance contrast or sharp edge density indicates faces/eyes/text rather than uniform sky or solid colors.
                return stdDev > 28.0 || avgGradient > 14.0;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }
        catch
        {
            return false;
        }
    }

    private void UpdateDarkCoverLiftRing(ImageSource? cover)
    {
        bool isDark = IsCoverOverallDark(cover);
        var ringAnim = new DoubleAnimation(isDark ? 1.0 : 0.0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        DarkCoverLiftRing.BeginAnimation(OpacityProperty, ringAnim);
    }

    private static bool IsCoverOverallDark(ImageSource? source)
    {
        if (source is not BitmapSource bmp || bmp.PixelWidth < 8 || bmp.PixelHeight < 8)
            return false;

        try
        {
            BitmapSource bgra = bmp.Format == PixelFormats.Bgra32
                ? bmp
                : new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);

            int w = bgra.PixelWidth;
            int h = bgra.PixelHeight;
            int stride = w * 4;
            int neededBytes = stride * h;
            byte[] pixels = ArrayPool<byte>.Shared.Rent(neededBytes);
            try
            {
                bgra.CopyPixels(pixels, stride, 0);

                int stepX = Math.Max(1, w / 24);
                int stepY = Math.Max(1, h / 24);
                double lumSum = 0;
                int count = 0;

                for (int y = 0; y < h; y += stepY)
                {
                    for (int x = 0; x < w; x += stepX)
                    {
                        int idx = y * stride + x * 4;
                        double lum = 0.114 * pixels[idx] + 0.587 * pixels[idx + 1] + 0.299 * pixels[idx + 2];
                        lumSum += lum;
                        count++;
                    }
                }

                return count > 0 && (lumSum / count) < 62.0;
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(pixels);
            }
        }
        catch
        {
            return false;
        }
    }

    private void CrossfadeCover(ImageSource? newCover)
    {
        Image incoming = _isLayerAActive ? CoverLayerB : CoverLayerA;
        Image outgoing = _isLayerAActive ? CoverLayerA : CoverLayerB;
        _isLayerAActive = !_isLayerAActive;

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(320))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        outgoing.BeginAnimation(OpacityProperty, fadeOut);

        if (newCover != null)
        {
            incoming.Source = newCover;
            incoming.Opacity = 0.0;
            var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(360))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            incoming.BeginAnimation(OpacityProperty, fadeIn);
        }
        else
        {
            incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(240)));
        }
    }

    private void StartRenderLoop()
    {
        if (_isRenderingHooked)
            return;

        _lastTimestamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnCompositionRendering;
        _isRenderingHooked = true;
    }

    private void StopRenderLoop()
    {
        if (!_isRenderingHooked)
            return;

        CompositionTarget.Rendering -= OnCompositionRendering;
        _isRenderingHooked = false;
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double deltaTime = (now - _lastTimestamp) / (double)Stopwatch.Frequency;
        _lastTimestamp = now;

        // Clamp deltaTime so window minimize/restore or frame hiccups never cause an angle jump.
        if (deltaTime <= 0)
            return;
        if (deltaTime > 0.05)
            deltaTime = 0.05;

        double secPerRev = Math.Clamp(SecondsPerRevolution, 4.0, 16.0);
        double targetVelocity = IsSpinning ? 360.0 / secPerRev : 0.0;

        if (IsSpinning)
        {
            // Smooth inertial acceleration up to steady-state speed.
            double accelFactor = 1.0 - Math.Exp(-deltaTime * 4.5);
            _currentVelocityDegPerSec += (targetVelocity - _currentVelocityDegPerSec) * accelFactor;
        }
        else
        {
            // Smooth viscous damping deceleration to natural rest.
            double dampFactor = Math.Exp(-deltaTime * 3.2);
            _currentVelocityDegPerSec *= dampFactor;

            if (_currentVelocityDegPerSec < 0.05)
            {
                _currentVelocityDegPerSec = 0.0;
                StopRenderLoop();
                return;
            }
        }

        _currentAngle = (_currentAngle + _currentVelocityDegPerSec * deltaTime) % 360.0;
        DiscRotateTransform.Angle = _currentAngle;
    }
}