using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WatchiM.Models;
using WatchiM.Services;
using WatchiM.ViewModels;
using DataFormats = System.Windows.DataFormats;
using DragDropEffects = System.Windows.DragDropEffects;
using DragEventArgs = System.Windows.DragEventArgs;

namespace WatchiM.Views;

/// <summary>
/// Independent translucent floating panel window for Playlist management and EQ/WASAPI configuration.
/// </summary>
public partial class PanelWindow : Window
{
    private readonly PanelViewModel _viewModel;
    private readonly MainViewModel _mainViewModel;
    private Window? _ownerWindow;
    private bool _suppressDeactivateAutoHide;
    private bool _isFadingOut;

    public PanelWindow(PanelViewModel viewModel, MainViewModel mainViewModel, Services.ThemeService? themeService = null)
    {
        themeService?.AttachToElement(this);
        InitializeComponent();
        _viewModel = viewModel;
        _mainViewModel = mainViewModel;
        DataContext = _viewModel;

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
        Loaded += (_, _) => SyncPinAndTopmostState();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
        };
    }

    public void ShowWithFade(Window owner)
    {
        _ownerWindow = owner;
        SyncPinAndTopmostState();

        _isFadingOut = false;
        PositionNearOwner(owner);
        if (!IsVisible)
        {
            Opacity = 0;
            Show();
        }
        SyncPinAndTopmostState();
        Activate();
        _mainViewModel.IsPanelOpen = true;

        var fadeIn = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(200))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(OpacityProperty, fadeIn);
    }

    /// <summary>
    /// Synchronizes floating panel pin/topmost state with Win32 Z-order, avoiding Windows owner-band
    /// Z-order constraints when the floating panel is pinned without the main window being topmost.
    /// </summary>
    public void SyncPinAndTopmostState()
    {
        bool shouldTopmost = _viewModel.IsPinned || _mainViewModel.IsTopmost;

        if (_ownerWindow != null)
        {
            Window? desiredOwner = (_mainViewModel.IsTopmost || !_viewModel.IsPinned) ? _ownerWindow : null;
            if (!ReferenceEquals(Owner, desiredOwner))
            {
                Owner = desiredOwner;
            }
        }

        if (Topmost != shouldTopmost)
        {
            Topmost = shouldTopmost;
        }

        if (IsLoaded)
        {
            DwmGlassHelper.ApplyTopmost(this, shouldTopmost);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PanelViewModel.IsPinned))
        {
            Dispatcher.BeginInvoke(SyncPinAndTopmostState);
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsTopmost))
        {
            Dispatcher.BeginInvoke(SyncPinAndTopmostState);
        }
    }

    public void HideWithFade()
    {
        if (!IsVisible || _isFadingOut)
            return;

        _isFadingOut = true;
        _mainViewModel.IsPanelOpen = false;

        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) =>
        {
            if (_isFadingOut)
            {
                _isFadingOut = false;
                Hide();
            }
        };
        BeginAnimation(OpacityProperty, fadeOut);
    }

    public void SyncPositionWithOwner(Window owner)
    {
        if (!IsVisible)
            return;

        PositionNearOwner(owner);
    }

    private void PositionNearOwner(Window owner)
    {
        Rect workArea = SystemParameters.WorkArea;
        double ownerW = owner.ActualWidth > 0 ? owner.ActualWidth : 796;
        double ownerH = owner.ActualHeight > 0 ? owner.ActualHeight : 316;
        double desiredLeft = owner.Left + (ownerW - Width) * 0.5 + 80;
        double desiredTop = owner.Top + ownerH - 6;

        // Flip above owner if bottom space is insufficient.
        if (desiredTop + Height > workArea.Bottom)
        {
            desiredTop = owner.Top - Height + 6;
        }

        Left = Math.Clamp(desiredLeft, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
        Top = Math.Clamp(desiredTop, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_suppressDeactivateAutoHide || _viewModel.IsPinned)
        {
            if ((_viewModel.IsPinned || _mainViewModel.IsTopmost) && IsVisible)
            {
                DwmGlassHelper.ApplyTopmost(this, true);
            }
            return;
        }

        HideWithFade();
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        if (e.OriginalSource is DependencyObject source && IsInsideInteractiveButton(source))
            return;

        try
        {
            DragMove();
        }
        catch
        {
            // Ignore if mouse was released before DragMove started.
        }
    }

    private static bool IsInsideInteractiveButton(DependencyObject element)
    {
        DependencyObject? current = element;
        while (current != null)
        {
            if (current is System.Windows.Controls.Primitives.ButtonBase)
                return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        HideWithFade();
    }

    private void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateAutoHide = true;
        try
        {
            _viewModel.AddFilesCommand.Execute(null);
        }
        finally
        {
            _suppressDeactivateAutoHide = false;
        }
    }

    private void OnAddFolderClick(object sender, RoutedEventArgs e)
    {
        _suppressDeactivateAutoHide = true;
        try
        {
            _viewModel.AddFolderCommand.Execute(null);
        }
        finally
        {
            _suppressDeactivateAutoHide = false;
        }
    }

    private void OnPlaylistMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PlaylistBox.SelectedItem is TrackItem track)
        {
            _viewModel.PlayTrackCommand.Execute(track);
        }
    }

    private void OnPlaylistDragEnter(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnPlaylistDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            bool shouldAutoPlay = _mainViewModel.CurrentTrack == null;
            _mainViewModel.ImportAndPlayPaths(paths, autoPlay: shouldAutoPlay);
        }
    }
}