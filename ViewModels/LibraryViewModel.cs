using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WatchiM.Models;
using WatchiM.Services;

namespace WatchiM.ViewModels;

/// <summary>
/// ViewModel for the iOS Liquid Glass Music Library & Settings workspace.
/// </summary>
public partial class LibraryViewModel : ObservableObject
{
    private readonly MusicLibraryService _libraryService;
    private readonly FileDialogService _fileDialogService;
    private readonly PlaylistService _playlistService;
    private readonly MainViewModel _mainViewModel;

    public PanelViewModel SettingsPanel { get; }
    public MainViewModel Player => _mainViewModel;

    public ObservableCollection<LibrarySong> DisplayedSongs { get; } = [];
    public ObservableCollection<CustomPlaylist> Playlists { get; } = [];
    public ObservableCollection<ArtistGroup> ArtistGroups { get; } = [];
    public ObservableCollection<AlbumGroup> AlbumGroups { get; } = [];

    public IReadOnlyList<LibrarySortOption> SortOptions { get; } =
    [
        new(LibrarySortMode.AddedDate, "加入日期"),
        new(LibrarySortMode.Duration, "时间"),
        new(LibrarySortMode.FileSize, "大小")
    ];

    [ObservableProperty]
    private LibrarySortOption _selectedSortOption = null!;

    [ObservableProperty]
    private bool _isSortDescending = true;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(SongCountText))]
    [NotifyPropertyChangedFor(nameof(IsSongListVisible))]
    [NotifyPropertyChangedFor(nameof(IsPlaylistsSubBarVisible))]
    [NotifyPropertyChangedFor(nameof(IsArtistsViewVisible))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsGridVisible))]
    [NotifyPropertyChangedFor(nameof(IsAlbumDetailVisible))]
    [NotifyPropertyChangedFor(nameof(ShowSearchAndSort))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private LibrarySegment _activeSegment = LibrarySegment.All;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(SongCountText))]
    [NotifyPropertyChangedFor(nameof(IsSongListVisible))]
    [NotifyPropertyChangedFor(nameof(IsPlaylistsSubBarVisible))]
    [NotifyPropertyChangedFor(nameof(IsArtistsViewVisible))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsGridVisible))]
    [NotifyPropertyChangedFor(nameof(IsAlbumDetailVisible))]
    [NotifyPropertyChangedFor(nameof(ShowSearchAndSort))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isSettingsSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(IsLibrarySettingsTabSelected))]
    [NotifyPropertyChangedFor(nameof(IsPlayerSettingsTabSelected))]
    private int _activeSettingsTab;

    public bool IsLibrarySettingsTabSelected => ActiveSettingsTab == 0;
    public bool IsPlayerSettingsTabSelected => ActiveSettingsTab == 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private CustomPlaylist? _selectedPlaylist;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private ArtistGroup? _selectedArtist;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    [NotifyPropertyChangedFor(nameof(IsAlbumsGridVisible))]
    [NotifyPropertyChangedFor(nameof(IsAlbumDetailVisible))]
    [NotifyPropertyChangedFor(nameof(IsSongListVisible))]
    private AlbumGroup? _selectedAlbum;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private bool _isScanning;

    [ObservableProperty]
    private string _scanStatusText = string.Empty;

    [ObservableProperty]
    private bool _isCreatingPlaylist;

    [ObservableProperty]
    private string _newPlaylistName = string.Empty;

    [ObservableProperty]
    private bool _hasFolders;

    public bool ShowSearchAndSort => !IsSettingsSelected;
    public bool IsPlaylistsSubBarVisible => !IsSettingsSelected && ActiveSegment == LibrarySegment.Playlists;
    public bool IsArtistsViewVisible => !IsSettingsSelected && ActiveSegment == LibrarySegment.Artists;
    public bool IsAlbumsGridVisible => !IsSettingsSelected && ActiveSegment == LibrarySegment.Albums && SelectedAlbum == null;
    public bool IsAlbumDetailVisible => !IsSettingsSelected && ActiveSegment == LibrarySegment.Albums && SelectedAlbum != null;
    public bool IsSongListVisible =>
        !IsSettingsSelected &&
        (ActiveSegment == LibrarySegment.All ||
         ActiveSegment == LibrarySegment.Playlists ||
         IsAlbumDetailVisible);

    public string HeaderTitle
    {
        get
        {
            if (IsSettingsSelected)
                return ActiveSettingsTab == 1 ? "播放器设置" : "音乐库设置";

            return ActiveSegment switch
            {
                LibrarySegment.Playlists => SelectedPlaylist?.Name ?? "我的歌单",
                LibrarySegment.Artists => SelectedArtist?.Name ?? "歌手",
                LibrarySegment.Albums => SelectedAlbum?.AlbumName ?? "专辑",
                _ => "音乐库"
            };
        }
    }

    public string SongCountText
    {
        get
        {
            if (IsSettingsSelected) return string.Empty;
            if (IsAlbumsGridVisible) return $"共 {AlbumGroups.Count} 张专辑";
            return $"共 {DisplayedSongs.Count} 首";
        }
    }

    public bool IsEmpty => !IsScanning && !IsSettingsSelected && !IsArtistsViewVisible &&
                           ((IsAlbumsGridVisible && AlbumGroups.Count == 0) ||
                            (IsSongListVisible && DisplayedSongs.Count == 0));

    public LibraryViewModel(
        MusicLibraryService libraryService,
        FileDialogService fileDialogService,
        PlaylistService playlistService,
        MainViewModel mainViewModel,
        PanelViewModel settingsPanel)
    {
        _libraryService = libraryService;
        _fileDialogService = fileDialogService;
        _playlistService = playlistService;
        _mainViewModel = mainViewModel;
        SettingsPanel = settingsPanel;
        _selectedSortOption = SortOptions[0];

        _mainViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentTrack))
            {
                SyncPlayingHighlight();
            }
        };
    }

    public void Initialize()
    {
        IsSortDescending = _mainViewModel.LibrarySortDescending;
        SelectedSortOption = SortOptions.FirstOrDefault(o => o.Mode == _mainViewModel.LibrarySortMode) ?? SortOptions[0];
        _ = InitializeAsync();
    }

    public async Task InitializeAsync()
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;

        await _libraryService.LoadAndHydrateAsync(
            onBatchReady: batch =>
            {
                if (IsSongListVisible && ActiveSegment == LibrarySegment.All && string.IsNullOrWhiteSpace(SearchQuery))
                {
                    _ = dispatcher.InvokeAsync(() =>
                    {
                        foreach (LibrarySong s in batch)
                        {
                            if (!DisplayedSongs.Contains(s))
                            {
                                DisplayedSongs.Add(s);
                            }
                        }
                        OnPropertyChanged(nameof(SongCountText));
                    }, System.Windows.Threading.DispatcherPriority.Background);
                }
            },
            onIndexLoaded: data =>
            {
                _ = dispatcher.InvokeAsync(() =>
                {
                    Playlists.Clear();
                    foreach (CustomPlaylist p in data.Playlists)
                    {
                        Playlists.Add(p);
                    }
                    HasFolders = data.Folders.Count > 0;
                }, System.Windows.Threading.DispatcherPriority.Background);
            }).ConfigureAwait(false);

        await dispatcher.InvokeAsync(() =>
        {
            HasFolders = _libraryService.Data.Folders.Count > 0;
            RefreshAllViews();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    public async Task OnFirstEntryIfNeededAsync()
    {
        if (_libraryService.Data.Folders.Count == 0 && !IsScanning)
        {
            await AddFolderAsync();
        }
    }

    [RelayCommand]
    private void BackToPlayer()
    {
        _mainViewModel.IsLibraryViewOpen = false;
    }

    [RelayCommand]
    private void SelectSegment(string indexStr)
    {
        if (!int.TryParse(indexStr, out int idx))
            return;

        IsSettingsSelected = false;
        SelectedAlbum = null;
        ActiveSegment = (LibrarySegment)Math.Clamp(idx, 0, 3);

        if (ActiveSegment == LibrarySegment.Playlists && SelectedPlaylist == null && Playlists.Count > 0)
        {
            SelectedPlaylist = Playlists[0];
        }
        if (ActiveSegment == LibrarySegment.Artists && SelectedArtist == null && ArtistGroups.Count > 0)
        {
            SelectedArtist = ArtistGroups[0];
        }

        RefreshAllViews();
    }

    [RelayCommand]
    private void ToggleSettings()
    {
        IsSettingsSelected = !IsSettingsSelected;
    }

    [RelayCommand]
    private void SelectSettingsTab(string indexStr)
    {
        if (int.TryParse(indexStr, out int tab))
        {
            ActiveSettingsTab = tab == 1 ? 1 : 0;
        }
    }

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        string? folder = _fileDialogService.PickFolder();
        if (string.IsNullOrWhiteSpace(folder))
            return;

        await ScanFoldersAsync([folder]);
    }

    [RelayCommand]
    private async Task RescanAllAsync()
    {
        if (_libraryService.Data.Folders.Count == 0)
        {
            await AddFolderAsync();
            return;
        }

        await ScanFoldersAsync(_libraryService.Data.Folders.ToList());
    }

    private async Task ScanFoldersAsync(IEnumerable<string> folders)
    {
        if (IsScanning)
            return;

        IsScanning = true;
        ScanStatusText = "正在扫描音乐文件夹...";
        var dispatcher = System.Windows.Application.Current?.Dispatcher ?? System.Windows.Threading.Dispatcher.CurrentDispatcher;

        try
        {
            await _libraryService.ScanFoldersAsync(
                folders,
                onBatchAdded: (batch, totalCount) =>
                {
                    _ = dispatcher.InvokeAsync(() =>
                    {
                        ScanStatusText = $"正在读取封面与曲目信息... 已扫描 {totalCount} 首";
                        if (ActiveSegment == LibrarySegment.All && string.IsNullOrWhiteSpace(SearchQuery))
                        {
                            foreach (LibrarySong s in batch)
                            {
                                DisplayedSongs.Add(s);
                            }
                            OnPropertyChanged(nameof(SongCountText));
                        }
                    }, System.Windows.Threading.DispatcherPriority.Background);
                });

            HasFolders = _libraryService.Data.Folders.Count > 0;
            RefreshAllViews();
        }
        finally
        {
            IsScanning = false;
            ScanStatusText = string.Empty;
        }
    }

    [RelayCommand]
    private void ToggleSortDirection()
    {
        IsSortDescending = !IsSortDescending;
    }

    [RelayCommand]
    private void SelectPlaylist(CustomPlaylist? playlist)
    {
        if (playlist == null)
            return;

        IsSettingsSelected = false;
        ActiveSegment = LibrarySegment.Playlists;
        SelectedPlaylist = playlist;
        RefreshDisplayedSongs();
    }

    [RelayCommand]
    private void SelectArtist(ArtistGroup? artist)
    {
        if (artist == null)
            return;

        SelectedArtist = artist;
        RefreshDisplayedSongs();
    }

    [RelayCommand]
    private void OpenAlbum(AlbumGroup? album)
    {
        if (album == null)
            return;

        SelectedAlbum = album;
        RefreshDisplayedSongs();
    }

    [RelayCommand]
    private void CloseAlbumDetail()
    {
        SelectedAlbum = null;
        OnPropertyChanged(nameof(SongCountText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void PlayAlbum(AlbumGroup? album)
    {
        if (album == null || album.Songs.Count == 0)
            return;

        LibrarySong first = album.Songs[0];
        _playlistService.SyncFromLibrary(album.Songs, first.FilePath);
        TrackItem? target = _playlistService.SelectByPath(first.FilePath);
        if (target != null)
        {
            _mainViewModel.PlayTrack(target);
        }
        _mainViewModel.IsLibraryViewOpen = false;
    }

    [RelayCommand]
    private void BeginCreatePlaylist()
    {
        IsSettingsSelected = false;
        ActiveSegment = LibrarySegment.Playlists;
        NewPlaylistName = string.Empty;
        IsCreatingPlaylist = true;
    }

    [RelayCommand]
    private void ConfirmCreatePlaylist()
    {
        string trimmed = NewPlaylistName.Trim();
        IsCreatingPlaylist = false;
        if (string.IsNullOrEmpty(trimmed))
            return;

        CustomPlaylist created = _libraryService.CreatePlaylist(trimmed);
        Playlists.Add(created);
        SelectPlaylist(created);
    }

    [RelayCommand]
    private void CancelCreatePlaylist()
    {
        IsCreatingPlaylist = false;
        NewPlaylistName = string.Empty;
    }

    [RelayCommand]
    private void DeletePlaylist(CustomPlaylist? playlist)
    {
        if (playlist == null)
            return;

        bool wasSelected = ReferenceEquals(SelectedPlaylist, playlist);
        _libraryService.DeletePlaylist(playlist);
        Playlists.Remove(playlist);

        if (wasSelected)
        {
            SelectedPlaylist = Playlists.FirstOrDefault();
            RefreshDisplayedSongs();
        }
    }

    [RelayCommand]
    private async Task PlaySongAndReturnAsync(LibrarySong? song)
    {
        if (song == null)
            return;

        bool exists = await Task.Run(() => File.Exists(song.FilePath));
        if (!exists)
            return;

        _playlistService.SyncFromLibrary(DisplayedSongs, song.FilePath);
        TrackItem? target = _playlistService.SelectByPath(song.FilePath);
        if (target != null)
        {
            _mainViewModel.PlayTrack(target);
        }

        _mainViewModel.IsLibraryViewOpen = false;
    }

    [RelayCommand]
    private void AddToQueue(LibrarySong? song)
    {
        if (song == null)
            return;

        _ = _mainViewModel.EnqueueTrackAsync(song.FilePath);
    }

    [RelayCommand]
    private void DeleteSong(LibrarySong? song)
    {
        if (song == null)
            return;

        if (ActiveSegment == LibrarySegment.Playlists && SelectedPlaylist != null)
        {
            _libraryService.RemoveSongFromPlaylist(SelectedPlaylist, song);
        }
        else
        {
            _libraryService.RemoveSongFromLibrary(song);
        }

        RefreshAllViews();
    }

    public void AddSongToPlaylist(CustomPlaylist playlist, LibrarySong song)
    {
        _libraryService.AddSongToPlaylist(playlist, song);
        if (ActiveSegment == LibrarySegment.Playlists && ReferenceEquals(SelectedPlaylist, playlist))
        {
            RefreshDisplayedSongs();
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        RefreshAllViews();
    }

    partial void OnSelectedSortOptionChanged(LibrarySortOption value)
    {
        if (value == null)
            return;
        _mainViewModel.LibrarySortMode = value.Mode;
        RefreshDisplayedSongs();
    }

    partial void OnIsSortDescendingChanged(bool value)
    {
        _mainViewModel.LibrarySortDescending = value;
        RefreshDisplayedSongs();
    }

    private void RefreshAllViews()
    {
        RebuildGroups();
        RefreshDisplayedSongs();
    }

    private void RebuildGroups()
    {
        string query = SearchQuery.Trim();
        IEnumerable<LibrarySong> all = _libraryService.Data.Songs;

        // Rebuild Artists
        ArtistGroups.Clear();
        var artists = all
            .GroupBy(s => s.DisplayArtist, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var songs = SortSongs(g).ToList();
                return new ArtistGroup
                {
                    Name = g.Key,
                    SongCount = songs.Count,
                    CoverThumbnail = songs.FirstOrDefault(s => s.CoverThumbnail != null)?.CoverThumbnail,
                    Songs = songs
                };
            })
            .Where(a => string.IsNullOrEmpty(query) || a.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(a => a.SongCount)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase);

        foreach (ArtistGroup a in artists)
        {
            ArtistGroups.Add(a);
        }

        if (SelectedArtist != null)
        {
            SelectedArtist = ArtistGroups.FirstOrDefault(
                a => string.Equals(a.Name, SelectedArtist.Name, StringComparison.OrdinalIgnoreCase));
        }
        SelectedArtist ??= ArtistGroups.FirstOrDefault();

        // Rebuild Albums
        AlbumGroups.Clear();
        var albums = all
            .GroupBy(s => s.DisplayAlbum, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var songs = SortSongs(g).ToList();
                return new AlbumGroup
                {
                    AlbumName = g.Key,
                    ArtistName = songs[0].DisplayArtist,
                    SongCount = songs.Count,
                    CoverThumbnail = songs.FirstOrDefault(s => s.CoverThumbnail != null)?.CoverThumbnail,
                    Songs = songs
                };
            })
            .Where(al => string.IsNullOrEmpty(query) ||
                         al.AlbumName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                         al.ArtistName.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(al => al.SongCount)
            .ThenBy(al => al.AlbumName, StringComparer.OrdinalIgnoreCase);

        foreach (AlbumGroup al in albums)
        {
            AlbumGroups.Add(al);
        }

        if (SelectedAlbum != null)
        {
            SelectedAlbum = AlbumGroups.FirstOrDefault(
                al => string.Equals(al.AlbumName, SelectedAlbum.AlbumName, StringComparison.OrdinalIgnoreCase));
        }
    }

    private void RefreshDisplayedSongs()
    {
        IEnumerable<LibrarySong> source = ActiveSegment switch
        {
            LibrarySegment.Playlists when SelectedPlaylist != null => ResolvePlaylistSongs(SelectedPlaylist),
            LibrarySegment.Playlists => Array.Empty<LibrarySong>(),
            LibrarySegment.Artists when SelectedArtist != null => SelectedArtist.Songs,
            LibrarySegment.Artists => Array.Empty<LibrarySong>(),
            LibrarySegment.Albums when SelectedAlbum != null => SelectedAlbum.Songs,
            LibrarySegment.Albums => Array.Empty<LibrarySong>(),
            _ => _libraryService.Data.Songs
        };

        string query = SearchQuery.Trim();
        if (!string.IsNullOrEmpty(query))
        {
            source = source.Where(s =>
                s.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.DisplayArtist.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                s.DisplayAlbum.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        DisplayedSongs.Clear();
        foreach (LibrarySong song in SortSongs(source))
        {
            DisplayedSongs.Add(song);
        }

        SyncPlayingHighlight();
        OnPropertyChanged(nameof(SongCountText));
        OnPropertyChanged(nameof(IsEmpty));
    }

    private IEnumerable<LibrarySong> ResolvePlaylistSongs(CustomPlaylist playlist)
    {
        var songMap = _libraryService.Data.Songs.ToDictionary(
            s => Path.GetFullPath(s.FilePath),
            StringComparer.OrdinalIgnoreCase);

        foreach (string p in playlist.SongPaths)
        {
            if (songMap.TryGetValue(Path.GetFullPath(p), out LibrarySong? matched))
            {
                yield return matched;
            }
        }
    }

    private IEnumerable<LibrarySong> SortSongs(IEnumerable<LibrarySong> source)
    {
        LibrarySortMode mode = SelectedSortOption?.Mode ?? LibrarySortMode.AddedDate;
        return mode switch
        {
            LibrarySortMode.Duration => IsSortDescending
                ? source.OrderByDescending(s => s.DurationSeconds)
                : source.OrderBy(s => s.DurationSeconds),
            LibrarySortMode.FileSize => IsSortDescending
                ? source.OrderByDescending(s => s.FileSizeBytes)
                : source.OrderBy(s => s.FileSizeBytes),
            _ => IsSortDescending
                ? source.OrderByDescending(s => s.AddedAtUtc)
                : source.OrderBy(s => s.AddedAtUtc)
        };
    }

    private void SyncPlayingHighlight()
    {
        string? currentPath = _mainViewModel.CurrentTrack?.FilePath;
        foreach (LibrarySong song in DisplayedSongs)
        {
            song.IsCurrentPlaying = !string.IsNullOrWhiteSpace(currentPath) &&
                                    string.Equals(
                                        Path.GetFullPath(song.FilePath),
                                        Path.GetFullPath(currentPath),
                                        StringComparison.OrdinalIgnoreCase);
        }
    }
}