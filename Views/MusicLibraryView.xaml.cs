using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WatchiM.Models;
using WatchiM.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace WatchiM.Views;

/// <summary>
/// Interaction logic for MusicLibraryView.xaml (segmented indicator slide, artist/album/playlist navigation).
/// </summary>
public partial class MusicLibraryView : UserControl
{
    public event EventHandler? DragWindowRequested;
    public event EventHandler? MinimizeRequested;
    public event EventHandler? MaximizeRequested;
    public event EventHandler? CloseRequested;

    public MusicLibraryView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is LibraryViewModel oldVm)
        {
            oldVm.PropertyChanged -= OnViewModelPropertyChanged;
        }
        if (e.NewValue is LibraryViewModel newVm)
        {
            newVm.PropertyChanged += OnViewModelPropertyChanged;
            AnimateSegmentIndicator(newVm.ActiveSegment, animate: false);
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LibraryViewModel.ActiveSegment) && DataContext is LibraryViewModel vm)
        {
            AnimateSegmentIndicator(vm.ActiveSegment, animate: true);
        }
    }

    private void AnimateSegmentIndicator(LibrarySegment segment, bool animate)
    {
        double targetX = (int)segment * 72.0;
        if (!animate)
        {
            SegmentSlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
            SegmentSlideTransform.X = targetX;
            return;
        }

        var anim = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(240))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        SegmentSlideTransform.BeginAnimation(TranslateTransform.XProperty, anim);
    }

    private void OnTopBarMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is FrameworkElement fe &&
            fe is not System.Windows.Controls.Button && fe is not System.Windows.Controls.TextBox)
        {
            DragWindowRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
        => MinimizeRequested?.Invoke(this, EventArgs.Empty);

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
        => MaximizeRequested?.Invoke(this, EventArgs.Empty);

    private void OnCloseClick(object sender, RoutedEventArgs e)
        => CloseRequested?.Invoke(this, EventArgs.Empty);

    private void OnArtistItemClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe &&
            fe.DataContext is ArtistGroup artist &&
            DataContext is LibraryViewModel vm)
        {
            vm.SelectArtistCommand.Execute(artist);
        }
    }

    private void OnSongsListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SongsListBox.SelectedItem is LibrarySong song && DataContext is LibraryViewModel vm)
        {
            vm.PlaySongAndReturnCommand.Execute(song);
        }
    }

    private void OnArtistSongsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is System.Windows.Controls.ListBox lb &&
            lb.SelectedItem is LibrarySong song &&
            DataContext is LibraryViewModel vm)
        {
            vm.PlaySongAndReturnCommand.Execute(song);
        }
    }

    private void OnNewPlaylistKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not LibraryViewModel vm)
            return;

        if (e.Key == Key.Enter)
        {
            vm.ConfirmCreatePlaylistCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelCreatePlaylistCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnSongRowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement row ||
            row.DataContext is not LibrarySong song ||
            DataContext is not LibraryViewModel vm ||
            row.ContextMenu is not ContextMenu menu)
        {
            return;
        }

        MenuItem? addToPlaylistItem = menu.Items.OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(m.Header?.ToString(), "添加到歌单", StringComparison.Ordinal));
        if (addToPlaylistItem == null)
            return;

        addToPlaylistItem.Items.Clear();
        if (vm.Playlists.Count == 0)
        {
            var emptyItem = new MenuItem
            {
                Header = "（暂无自建歌单）",
                IsEnabled = false,
                Style = (Style)FindResource("GlowMenuItemStyle")
            };
            addToPlaylistItem.Items.Add(emptyItem);
            return;
        }

        var itemStyle = (Style)FindResource("GlowMenuItemStyle");
        foreach (CustomPlaylist playlist in vm.Playlists)
        {
            var sub = new MenuItem
            {
                Header = playlist.Name,
                Style = itemStyle
            };
            CustomPlaylist targetPlaylist = playlist;
            sub.Click += (_, _) => vm.AddSongToPlaylist(targetPlaylist, song);
            addToPlaylistItem.Items.Add(sub);
        }
    }
}
