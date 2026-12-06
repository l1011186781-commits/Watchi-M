using System.IO;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WatchiM.Audio;
using WatchiM.Models;
using WatchiM.Services;
using Application = System.Windows.Application;

namespace WatchiM.ViewModels;

/// <summary>
/// ViewModel for the main floating desktop player window.
/// </summary>
public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly AudioEngine _audioEngine;
    private readonly PlaylistService _playlistService;
    private readonly MetadataService _metadataService;
    private readonly LrcParserService _lrcParserService;
    private readonly FileDialogService _fileDialogService;
    private readonly TrayIconService _trayIconService;
    private readonly ThemeService _themeService;
    private readonly DispatcherTimer _progressTimer;

    private IReadOnlyList<LyricLine> _lyrics = Array.Empty<LyricLine>();
    private int _activeLyricIndex = -1;
    private bool _lyricsInitializedForTrack;
    private bool _isScrubbing;
    private bool _isUpdatingPositionFromEngine;
    private double _preMuteVolume = 0.8;
    private bool _deferLibraryScaleUpdates;
    private bool _hasPendingLibraryScaleUpdate;
    private CancellationTokenSource? _trackSwitchCts;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private TrackItem? _currentTrack;

    [ObservableProperty]
    private ImageSource? _currentCover;

    [ObservableProperty]
    private double _positionSeconds;

    [ObservableProperty]
    private double _durationSeconds = 1;

    [ObservableProperty]
    private TimeSpan _positionTime;

    [ObservableProperty]
    private TimeSpan _durationTime;

    [ObservableProperty]
    private double _volume = 0.8;

    [ObservableProperty]
    private bool _isMuted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShuffleEnabled))]
    [NotifyPropertyChangedFor(nameof(LoopModeTooltip))]
    private PlaybackMode _playbackMode = PlaybackMode.ListLoop;

    public bool IsShuffleEnabled => PlaybackMode == PlaybackMode.Shuffle;

    [ObservableProperty]
    private double _vinylSecondsPerRevolution = 8.0;

    [ObservableProperty]
    private bool _isTopmost;

    [ObservableProperty]
    private bool _isPanelOpen;

    [ObservableProperty]
    private bool _isVolumePopupOpen;

    [ObservableProperty]
    private bool _isLibraryViewOpen;

    [ObservableProperty]
    private double _playerScale = 1.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentLyricFontSize))]
    [NotifyPropertyChangedFor(nameof(SecondaryLyricFontSize))]
    [NotifyPropertyChangedFor(nameof(Mid3DLyricFontSize))]
    [NotifyPropertyChangedFor(nameof(Far3DLyricFontSize))]
    [NotifyPropertyChangedFor(nameof(LyricAreaFixedHeight))]
    private double _playerFontSize = 22.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LyricLineMargin))]
    [NotifyPropertyChangedFor(nameof(LyricAreaFixedHeight))]
    private double _lyricLineSpacing = 5.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryAutoScale))]
    private double _libraryWidth = 900;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryAutoScale))]
    private double _libraryHeight = 580;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryAutoScale))]
    private bool _isLibraryMaximized;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryAutoScale))]
    private double _maximizedLibraryWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryAutoScale))]
    private double _maximizedLibraryHeight;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibraryBodyFontSize))]
    [NotifyPropertyChangedFor(nameof(LibraryTitleFontSize))]
    [NotifyPropertyChangedFor(nameof(LibraryMetaFontSize))]
    private double _libraryFontSize = 13.0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsClassicLyricsMode))]
    [NotifyPropertyChangedFor(nameof(IsUltraTilt3DLyricsMode))]
    [NotifyPropertyChangedFor(nameof(IsLyricsHidden))]
    [NotifyPropertyChangedFor(nameof(IsLyricsVisible))]
    [NotifyPropertyChangedFor(nameof(Is3DLyricsEnabled))]
    private LyricDisplayMode _lyricDisplayMode = LyricDisplayMode.Classic;

    public bool IsClassicLyricsMode => LyricDisplayMode == LyricDisplayMode.Classic;
    public bool IsUltraTilt3DLyricsMode => LyricDisplayMode == LyricDisplayMode.UltraTilt3D;
    public bool IsLyricsHidden => LyricDisplayMode == LyricDisplayMode.Hidden;
    public bool IsLyricsVisible => LyricDisplayMode != LyricDisplayMode.Hidden;
    public bool Is3DLyricsEnabled => LyricDisplayMode == LyricDisplayMode.UltraTilt3D;

    public double? PlayerWindowLeft { get; private set; }
    public double? PlayerWindowTop { get; private set; }
    public double? LibraryWindowLeft { get; private set; }
    public double? LibraryWindowTop { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LyricFarOpacity))]
    [NotifyPropertyChangedFor(nameof(LyricMidOpacity))]
    [NotifyPropertyChangedFor(nameof(LyricOutlineShadowOpacity))]
    [NotifyPropertyChangedFor(nameof(LyricOutlineBlurRadius))]
    private bool _isLyricContrastBoostEnabled = true;

    public double LyricFarOpacity => IsLyricContrastBoostEnabled ? 0.56 : 0.28;
    public double LyricMidOpacity => IsLyricContrastBoostEnabled ? 0.80 : 0.58;
    public double LyricOutlineShadowOpacity => IsLyricContrastBoostEnabled ? 0.94 : 0.0;
    public double LyricOutlineBlurRadius => IsLyricContrastBoostEnabled ? 5.5 : 0.0;

    [ObservableProperty]
    private IReadOnlyList<LyricLine> _timedLyrics = Array.Empty<LyricLine>();

    [ObservableProperty]
    private int _activeTimedLyricIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFrostedSpindleMode))]
    [NotifyPropertyChangedFor(nameof(IsSubtleHoleSpindleMode))]
    [NotifyPropertyChangedFor(nameof(IsHiddenSpindleMode))]
    private VinylSpindleMode _vinylSpindleMode = VinylSpindleMode.FrostedCap;

    [ObservableProperty]
    private bool _isSpindleSmartAvoidanceEnabled = true;

    public bool IsFrostedSpindleMode => VinylSpindleMode == VinylSpindleMode.FrostedCap;
    public bool IsSubtleHoleSpindleMode => VinylSpindleMode == VinylSpindleMode.SubtleHole;
    public bool IsHiddenSpindleMode => VinylSpindleMode == VinylSpindleMode.Hidden;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeName))]
    private bool _isDarkTheme = true;

    public string ThemeName => IsDarkTheme ? "墨璃" : "云璃";

    public double CurrentLyricFontSize
    {
        get
        {
            double baseSize = Math.Clamp(PlayerFontSize, 16.0, 32.0);
            int len = CurrentLyricText?.Length ?? 0;
            if (len <= 24) return baseSize;
            if (len <= 40) return Math.Round(baseSize * 0.84, 1);
            if (len <= 60) return Math.Round(baseSize * 0.75, 1);
            return Math.Round(baseSize * 0.68, 1);
        }
    }

    public double SecondaryLyricFontSize => Math.Round(Math.Clamp(PlayerFontSize * 0.62, 11.0, 20.0), 1);
    public double Mid3DLyricFontSize => Math.Round(Math.Clamp(PlayerFontSize * 0.76, 12.0, 24.0), 1);
    public double Far3DLyricFontSize => Math.Round(Math.Clamp(PlayerFontSize * 0.64, 11.0, 20.0), 1);

    /// <summary>
    /// Constant height for the lyric display container (scales only with settings, never per-line text length)
    /// so player transport buttons never jump up and down on long wrapped lyrics.
    /// </summary>
    public double LyricAreaFixedHeight
    {
        get
        {
            double font = Math.Clamp(PlayerFontSize, 16.0, 32.0);
            double gap = Math.Clamp(LyricLineSpacing, 0.0, 18.0);
            return Math.Round(144.0 + font * 2.8 + gap * 4.0);
        }
    }

    public System.Windows.Thickness LyricLineMargin => new(0, 0, 0, Math.Clamp(LyricLineSpacing, 0.0, 18.0));

    public double LibraryBodyFontSize => Math.Round(Math.Clamp(LibraryFontSize, 11.0, 18.0), 1);
    public double LibraryTitleFontSize => Math.Round(LibraryBodyFontSize + 2.0, 1);
    public double LibraryMetaFontSize => Math.Round(Math.Max(10.0, LibraryBodyFontSize - 2.0), 1);

    public double LibraryAutoScale
    {
        get
        {
            double w = IsLibraryMaximized && MaximizedLibraryWidth > 0 ? MaximizedLibraryWidth : LibraryWidth;
            double h = IsLibraryMaximized && MaximizedLibraryHeight > 0 ? MaximizedLibraryHeight : LibraryHeight;
            double ratio = Math.Min(w / 900.0, h / 580.0);
            return Math.Round(Math.Clamp(ratio, 0.88, 1.75), 3);
        }
    }

    public LibrarySortMode LibrarySortMode { get; set; } = LibrarySortMode.AddedDate;
    public bool LibrarySortDescending { get; set; } = true;

    [ObservableProperty]
    private LyricLine? _prev2Lyric;

    [ObservableProperty]
    private LyricLine? _previousLyric;

    [ObservableProperty]
    private LyricLine? _currentLyric;

    [ObservableProperty]
    private LyricLine? _nextLyric;

    [ObservableProperty]
    private LyricLine? _next2Lyric;

    [ObservableProperty]
    private string _prev2LyricText = string.Empty;

    [ObservableProperty]
    private string _previousLyricText = "Watchi M";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentLyricFontSize))]
    private string _currentLyricText = "拖入音乐文件或文件夹开始聆听";

    [ObservableProperty]
    private string _nextLyricText = string.Empty;

    [ObservableProperty]
    private string _next2LyricText = string.Empty;

    [ObservableProperty]
    private bool _hasTimedLyrics;

    [ObservableProperty]
    private int _lyricChangeToken;

    [ObservableProperty]
    private string? _statusNotification;

    public event EventHandler? TogglePanelRequested;
    public event EventHandler? MinimizeWindowRequested;
    public event EventHandler? ToggleMaximizeRequested;
    public event EventHandler? MinimizeToTrayRequested;
    public event EventHandler? ExitApplicationRequested;
    public event EventHandler? PersistStateRequested;

    public string LoopModeTooltip => PlaybackMode switch
    {
        PlaybackMode.ListLoop => "列表循环",
        PlaybackMode.SingleLoop => "单曲循环",
        PlaybackMode.Sequential => "顺序播放",
        PlaybackMode.Shuffle => "随机播放",
        _ => "列表循环"
    };

    public MainViewModel(
        AudioEngine audioEngine,
        PlaylistService playlistService,
        MetadataService metadataService,
        LrcParserService lrcParserService,
        FileDialogService fileDialogService,
        TrayIconService trayIconService,
        ThemeService themeService)
    {
        _audioEngine = audioEngine;
        _playlistService = playlistService;
        _metadataService = metadataService;
        _lrcParserService = lrcParserService;
        _fileDialogService = fileDialogService;
        _trayIconService = trayIconService;
        _themeService = themeService;

        _audioEngine.PlaybackStateChanged += OnAudioPlaybackStateChanged;
        _audioEngine.TrackEnded += OnAudioTrackEnded;
        _audioEngine.StatusMessageRaised += OnAudioStatusMessageRaised;

        _progressTimer = new DispatcherTimer(DispatcherPriority.Normal)
        {
            Interval = TimeSpan.FromMilliseconds(25)
        };
        _progressTimer.Tick += OnProgressTick;
        _progressTimer.Start();
    }

    public void InitializeFromSettings(AppSettings settings)
    {
        Volume = settings.Volume;
        PlaybackMode mode = Enum.IsDefined(settings.PlaybackMode)
            ? settings.PlaybackMode
            : PlaybackMode.ListLoop;
        if (settings.IsShuffleEnabled && mode != PlaybackMode.Shuffle)
        {
            mode = PlaybackMode.Shuffle;
        }
        PlaybackMode = mode;
        VinylSecondsPerRevolution = settings.VinylSecondsPerRevolution;
        PlayerScale = Math.Clamp(settings.PlayerScale <= 0 ? 1.0 : settings.PlayerScale, 0.65, 1.60);
        PlayerFontSize = Math.Clamp(settings.PlayerFontSize <= 0 ? 22.0 : settings.PlayerFontSize, 16.0, 32.0);
        LyricLineSpacing = Math.Clamp(settings.LyricLineSpacing < 0 ? 5.0 : settings.LyricLineSpacing, 0.0, 18.0);
        LibraryWidth = Math.Clamp(settings.LibraryWidth <= 0 ? 900 : settings.LibraryWidth, 780, 1800);
        LibraryHeight = Math.Clamp(settings.LibraryHeight <= 0 ? 580 : settings.LibraryHeight, 520, 1200);
        LibraryFontSize = Math.Clamp(settings.LibraryFontSize <= 0 ? 13.0 : settings.LibraryFontSize, 11.0, 18.0);
        LyricDisplayMode mode3d = Enum.IsDefined(settings.LyricDisplayMode) ? settings.LyricDisplayMode : LyricDisplayMode.Classic;
        if (settings.Is3DLyricsEnabled && mode3d == LyricDisplayMode.Classic)
        {
            mode3d = LyricDisplayMode.UltraTilt3D;
        }
        LyricDisplayMode = mode3d;
        VinylSpindleMode = Enum.IsDefined(settings.VinylSpindleMode) ? settings.VinylSpindleMode : VinylSpindleMode.FrostedCap;
        IsSpindleSmartAvoidanceEnabled = settings.IsSpindleSmartAvoidanceEnabled;
        IsLyricContrastBoostEnabled = settings.IsLyricContrastBoostEnabled;
        _themeService.ApplyLibraryTypographyAndScale(LibraryFontSize, LibraryAutoScale);
        IsDarkTheme = settings.IsDarkTheme;
        _themeService.ApplyTheme(IsDarkTheme, animate: false);
        LibrarySortMode = settings.LibrarySortMode;
        LibrarySortDescending = settings.LibrarySortDescending;
        IsTopmost = settings.IsTopmost;
        _trayIconService.UpdateTopmostState(IsTopmost);

        PlayerWindowLeft = settings.PlayerWindowLeft ?? settings.WindowLeft;
        PlayerWindowTop = settings.PlayerWindowTop ?? settings.WindowTop;
        LibraryWindowLeft = settings.LibraryWindowLeft;
        LibraryWindowTop = settings.LibraryWindowTop;

        _audioEngine.ConfigureAudioSettings(
            settings.AudioDeviceId,
            settings.UseExclusiveMode,
            settings.IsEqualizerEnabled,
            settings.EqualizerGains,
            settings.IsSoftLimiterEnabled,
            settings.Volume);

        RefreshEmptyLyrics();
        _ = RestoreSavedPlaylistAsync(settings.PlaylistPaths, settings.CurrentTrackPath);
    }

    private async Task RestoreSavedPlaylistAsync(List<string> savedPaths, string? currentTrackPath)
    {
        var candidatePaths = new List<string>(savedPaths.Count + 1);
        candidatePaths.AddRange(savedPaths);
        if (!string.IsNullOrWhiteSpace(currentTrackPath))
        {
            candidatePaths.Add(currentTrackPath);
        }

        if (candidatePaths.Count > 0)
        {
            await _playlistService.ImportPathsAsync(candidatePaths);
        }

        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        await dispatcher.InvokeAsync(() =>
        {
            TrackItem? restored = _playlistService.SelectByPath(currentTrackPath)
                                  ?? _playlistService.Tracks.FirstOrDefault();

            if (restored != null)
            {
                _ = PrepareTrackPresentationAsync(restored, CancellationToken.None);
            }
        }, DispatcherPriority.Background);
    }

    public (double Left, double Top) GetPreferredWindowPosition(bool forLibrary, double width, double height)
    {
        double? savedLeft = forLibrary ? LibraryWindowLeft : PlayerWindowLeft;
        double? savedTop = forLibrary ? LibraryWindowTop : PlayerWindowTop;
        return SettingsService.EnsureWithinWorkArea(savedLeft, savedTop, width, height);
    }

    public void UpdateWindowPosition(bool forLibrary, double left, double top)
    {
        if (forLibrary)
        {
            LibraryWindowLeft = left;
            LibraryWindowTop = top;
        }
        else
        {
            PlayerWindowLeft = left;
            PlayerWindowTop = top;
        }
    }

    public AppSettings ExportSettings(
        bool isPanelPinned,
        double[] eqGains,
        List<CustomEqualizerPresetData> customEqPresets,
        double? panelLeft,
        double? panelTop)
    {
        return new AppSettings
        {
            PlaylistPaths = _playlistService.Tracks.Select(t => t.FilePath).ToList(),
            CurrentTrackPath = CurrentTrack?.FilePath,
            Volume = Volume,
            IsShuffleEnabled = IsShuffleEnabled,
            PlaybackMode = PlaybackMode,
            WindowLeft = PlayerWindowLeft,
            WindowTop = PlayerWindowTop,
            PlayerWindowLeft = PlayerWindowLeft,
            PlayerWindowTop = PlayerWindowTop,
            LibraryWindowLeft = LibraryWindowLeft,
            LibraryWindowTop = LibraryWindowTop,
            PanelWindowLeft = panelLeft,
            PanelWindowTop = panelTop,
            IsTopmost = IsTopmost,
            VinylSecondsPerRevolution = VinylSecondsPerRevolution,
            AudioDeviceId = _audioEngine.SelectedDeviceId,
            UseExclusiveMode = _audioEngine.UseExclusiveMode,
            IsEqualizerEnabled = _audioEngine.IsEqualizerEnabled,
            EqualizerGains = eqGains,
            CustomEqualizerPresets = customEqPresets,
            IsSoftLimiterEnabled = _audioEngine.IsSoftLimiterEnabled,
            IsPanelPinned = isPanelPinned,
            PlayerScale = PlayerScale,
            PlayerFontSize = PlayerFontSize,
            LyricLineSpacing = LyricLineSpacing,
            Is3DLyricsEnabled = Is3DLyricsEnabled,
            LyricDisplayMode = LyricDisplayMode,
            VinylSpindleMode = VinylSpindleMode,
            IsSpindleSmartAvoidanceEnabled = IsSpindleSmartAvoidanceEnabled,
            IsLyricContrastBoostEnabled = IsLyricContrastBoostEnabled,
            LibraryWidth = LibraryWidth,
            LibraryHeight = LibraryHeight,
            LibraryFontSize = LibraryFontSize,
            IsDarkTheme = IsDarkTheme,
            LibrarySortMode = LibrarySortMode,
            LibrarySortDescending = LibrarySortDescending
        };
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
    }

    partial void OnIsTopmostChanged(bool value)
    {
        _trayIconService.UpdateTopmostState(value);
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        _themeService.ApplyTheme(value, animate: true);
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    public void RequestPersistState()
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Defers DynamicResource font/card scale recalculations during active window resize drags,
    /// then flushes a single exact update on mouse release so final static appearance is 100% identical.
    /// </summary>
    public void SetTypographyScaleDeferred(bool defer)
    {
        if (_deferLibraryScaleUpdates == defer)
            return;

        _deferLibraryScaleUpdates = defer;
        if (!defer && _hasPendingLibraryScaleUpdate)
        {
            _hasPendingLibraryScaleUpdate = false;
            _themeService.ApplyLibraryTypographyAndScale(LibraryFontSize, LibraryAutoScale);
        }
    }

    private void RequestLibraryScaleUpdate()
    {
        if (_deferLibraryScaleUpdates)
        {
            _hasPendingLibraryScaleUpdate = true;
            return;
        }
        _themeService.ApplyLibraryTypographyAndScale(LibraryFontSize, LibraryAutoScale);
    }

    partial void OnLibraryFontSizeChanged(double value)
    {
        _themeService.ApplyLibraryTypographyAndScale(value, LibraryAutoScale);
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnLibraryWidthChanged(double value) => RequestLibraryScaleUpdate();

    partial void OnLibraryHeightChanged(double value) => RequestLibraryScaleUpdate();

    partial void OnIsLibraryMaximizedChanged(bool value) => RequestLibraryScaleUpdate();

    partial void OnMaximizedLibraryWidthChanged(double value)
    {
        if (IsLibraryMaximized)
        {
            RequestLibraryScaleUpdate();
        }
    }

    partial void OnMaximizedLibraryHeightChanged(double value)
    {
        if (IsLibraryMaximized)
        {
            RequestLibraryScaleUpdate();
        }
    }

    partial void OnLyricDisplayModeChanged(LyricDisplayMode value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void SelectLyricDisplayMode(string modeStr)
    {
        if (int.TryParse(modeStr, out int m) && Enum.IsDefined((LyricDisplayMode)m))
        {
            LyricDisplayMode = (LyricDisplayMode)m;
        }
    }

    [RelayCommand]
    private void ToggleHideLyrics()
    {
        LyricDisplayMode = IsLyricsHidden ? LyricDisplayMode.Classic : LyricDisplayMode.Hidden;
    }

    partial void OnIsLyricContrastBoostEnabledChanged(bool value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnVinylSpindleModeChanged(VinylSpindleMode value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnIsSpindleSmartAvoidanceEnabledChanged(bool value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void SelectSpindleMode(string modeStr)
    {
        if (int.TryParse(modeStr, out int m) && Enum.IsDefined((VinylSpindleMode)m))
        {
            VinylSpindleMode = (VinylSpindleMode)m;
        }
    }

    partial void OnPlayerFontSizeChanged(double value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnLyricLineSpacingChanged(double value)
    {
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ResetPlayerTypography()
    {
        PlayerFontSize = 22.0;
        LyricLineSpacing = 5.0;
    }

    [RelayCommand]
    private void ResetLibraryTypography()
    {
        LibraryFontSize = 13.0;
    }

    public void AdjustPlayerScale(double delta)
    {
        PlayerScale = Math.Round(Math.Clamp(PlayerScale + delta, 0.65, 1.60), 2);
    }

    public void ImportAndPlayPaths(IEnumerable<string> paths, bool autoPlay = true)
    {
        _ = ImportAndPlayPathsAsync(paths.ToList(), autoPlay);
    }

    public async Task ImportAndPlayPathsAsync(IReadOnlyList<string> pathList, bool autoPlay = true)
    {
        string? droppedLrc = pathList.FirstOrDefault(
            p => Path.GetExtension(p).Equals(".lrc", StringComparison.OrdinalIgnoreCase) && File.Exists(p));
        if (droppedLrc != null)
        {
            await LoadLrcFromFileAsync(droppedLrc);
        }

        IReadOnlyList<TrackItem> added = await _playlistService.ImportPathsAsync(pathList);
        if (added.Count > 0 && autoPlay)
        {
            PlayTrack(added[0]);
        }
    }

    public void LoadLrcFromFile(string lrcPath)
    {
        _ = LoadLrcFromFileAsync(lrcPath);
    }

    public async Task LoadLrcFromFileAsync(string lrcPath)
    {
        IReadOnlyList<LyricLine> loaded = await Task.Run(() => LrcParserService.LoadFromLrcFile(lrcPath, DurationTime));
        if (loaded.Count > 0)
        {
            _lyrics = loaded;
            TimedLyrics = loaded;
            _activeLyricIndex = -1;
            ActiveTimedLyricIndex = -1;
            _lyricsInitializedForTrack = false;
            HasTimedLyrics = true;
            UpdateLyricsForPosition(PositionTime, forceNotify: true);
        }
    }

    public void PlayTrack(TrackItem track)
    {
        _ = PlayTrackAsync(track);
    }

    private async Task PlayTrackAsync(TrackItem track)
    {
        _trackSwitchCts?.Cancel();
        _trackSwitchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _trackSwitchCts = cts;
        CancellationToken ct = cts.Token;
        Dispatcher uiDispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        _playlistService.SetCurrentTrack(track);
        CurrentTrack = track;
        DurationTime = track.Duration;
        DurationSeconds = Math.Max(1.0, track.Duration.TotalSeconds);
        PositionTime = TimeSpan.Zero;
        PositionSeconds = 0;

        try
        {
            bool exists = await Task.Run(() => File.Exists(track.FilePath), ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested)
                return;

            await uiDispatcher.InvokeAsync(async () =>
            {
                if (ct.IsCancellationRequested)
                    return;

                if (!exists)
                {
                    ShowNotification($"文件不存在：{Path.GetFileName(track.FilePath)}");
                    return;
                }

                Task presentationTask = PrepareTrackPresentationAsync(track, ct);
                // Execute MediaFoundation & WasapiOut init on MTA ThreadPool thread so UI stays non-blocking and COM never deadlocks
                await Task.Run(() => _audioEngine.LoadAndPlay(track.FilePath, autoPlay: true, track.SampleRate, track.BitsPerSample), ct);
                if (ct.IsCancellationRequested)
                    return;

                if (_audioEngine.TotalTime > TimeSpan.Zero)
                {
                    DurationTime = _audioEngine.TotalTime;
                    DurationSeconds = Math.Max(1.0, _audioEngine.TotalTime.TotalSeconds);
                }

                await presentationTask;
                if (!ct.IsCancellationRequested)
                {
                    PersistStateRequested?.Invoke(this, EventArgs.Empty);
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer rapid track switch.
        }
    }

    public bool EnqueueTrack(string filePath)
    {
        _ = EnqueueTrackAsync(filePath);
        return true;
    }

    public async Task<bool> EnqueueTrackAsync(string filePath)
    {
        (TrackItem? track, bool added) = await Task.Run(() => _playlistService.EnqueueFile(filePath));
        if (track == null)
            return false;

        if (CurrentTrack == null)
        {
            _playlistService.SetCurrentTrack(track);
            await PrepareTrackPresentationAsync(track, CancellationToken.None);
        }

        PersistStateRequested?.Invoke(this, EventArgs.Empty);
        ShowNotification(added ? $"已加入播放队列：{track.DisplayTitle}" : $"已在播放队列中：{track.DisplayTitle}");
        return true;
    }

    public void BeginScrub()
    {
        _isScrubbing = true;
    }

    public void UpdateScrubPreview(double seconds)
    {
        double clamped = Math.Clamp(seconds, 0, Math.Max(1, DurationSeconds));
        var previewTime = TimeSpan.FromSeconds(clamped);
        _isUpdatingPositionFromEngine = true;
        try
        {
            PositionSeconds = clamped;
            PositionTime = previewTime;
        }
        finally
        {
            _isUpdatingPositionFromEngine = false;
        }
        UpdateLyricsForPosition(previewTime, forceNotify: false);
    }

    public void EndScrub(double seconds)
    {
        _ = EndScrubAsync(seconds);
    }

    private async Task EndScrubAsync(double seconds)
    {
        _isScrubbing = false;
        if (CurrentTrack == null)
            return;

        TrackItem track = CurrentTrack;
        if (!_audioEngine.IsLoaded)
        {
            await Task.Run(() => _audioEngine.LoadAndPlay(track.FilePath, autoPlay: false, track.SampleRate, track.BitsPerSample));
        }

        TimeSpan effectiveTotal = _audioEngine.TotalTime > TimeSpan.Zero ? _audioEngine.TotalTime : DurationTime;
        if (effectiveTotal > TimeSpan.Zero)
        {
            DurationTime = effectiveTotal;
            DurationSeconds = Math.Max(1.0, effectiveTotal.TotalSeconds);
        }

        double maxSec = effectiveTotal.TotalSeconds > 0.3
            ? effectiveTotal.TotalSeconds - 0.25
            : Math.Max(0.0, effectiveTotal.TotalSeconds);
        var target = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, maxSec));

        _isUpdatingPositionFromEngine = true;
        try
        {
            PositionTime = target;
            PositionSeconds = target.TotalSeconds;
        }
        finally
        {
            _isUpdatingPositionFromEngine = false;
        }
        UpdateLyricsForPosition(target, forceNotify: true);

        await _audioEngine.SeekAsync(target);
    }

    partial void OnPositionSecondsChanged(double value)
    {
        if (_isUpdatingPositionFromEngine)
            return;

        if (_isScrubbing)
        {
            PositionTime = TimeSpan.FromSeconds(Math.Clamp(value, 0, Math.Max(1.0, DurationSeconds)));
        }
    }

    [RelayCommand]
    private async Task TogglePlayPauseAsync()
    {
        if (CurrentTrack == null)
        {
            if (_playlistService.Tracks.Count > 0)
            {
                PlayTrack(_playlistService.Tracks[0]);
            }
            else
            {
                OpenFiles();
            }
            return;
        }

        TrackItem track = CurrentTrack;
        if (!_audioEngine.IsLoaded)
        {
            await Task.Run(() => _audioEngine.LoadAndPlay(track.FilePath, autoPlay: true, track.SampleRate, track.BitsPerSample));
            return;
        }

        await Task.Run(() => _audioEngine.TogglePlayPause());
    }

    [RelayCommand]
    private void NextTrack()
    {
        TrackItem? next = _playlistService.GetNextTrack(PlaybackMode, IsShuffleEnabled, isAutoAdvance: false);
        if (next != null)
        {
            PlayTrack(next);
        }
    }

    [RelayCommand]
    private void PreviousTrack()
    {
        TrackItem? prev = _playlistService.GetPreviousTrack(IsShuffleEnabled);
        if (prev != null)
        {
            PlayTrack(prev);
        }
    }

    [RelayCommand]
    private void CyclePlaybackMode()
    {
        PlaybackMode = PlaybackMode switch
        {
            PlaybackMode.ListLoop => PlaybackMode.SingleLoop,
            PlaybackMode.SingleLoop => PlaybackMode.Sequential,
            PlaybackMode.Sequential => PlaybackMode.Shuffle,
            _ => PlaybackMode.ListLoop
        };
        OnPropertyChanged(nameof(LoopModeTooltip));
        OnPropertyChanged(nameof(IsShuffleEnabled));
        PersistStateRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void TogglePanel()
    {
        TogglePanelRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void OpenMusicLibrary()
    {
        IsLibraryViewOpen = true;
    }

    [RelayCommand]
    private void MinimizeWindow()
    {
        MinimizeWindowRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ToggleMaximizeWindow()
    {
        ToggleMaximizeRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void LoadLrcFile()
    {
        string? lrcPath = _fileDialogService.PickLrcFile();
        if (!string.IsNullOrWhiteSpace(lrcPath))
        {
            LoadLrcFromFile(lrcPath);
        }
    }

    [RelayCommand]
    private void ToggleVolumePopup()
    {
        IsVolumePopupOpen = !IsVolumePopupOpen;
    }

    [RelayCommand]
    private void ToggleMute()
    {
        if (IsMuted)
        {
            IsMuted = false;
            Volume = _preMuteVolume > 0.01 ? _preMuteVolume : 0.6;
        }
        else
        {
            _preMuteVolume = Volume;
            IsMuted = true;
            Volume = 0;
        }
    }

    [RelayCommand]
    public void ToggleTopmost()
    {
        IsTopmost = !IsTopmost;
        _trayIconService.UpdateTopmostState(IsTopmost);
    }

    [RelayCommand]
    public void OpenFiles()
    {
        string[]? files = _fileDialogService.PickAudioFiles();
        if (files != null && files.Length > 0)
        {
            ImportAndPlayPaths(files, autoPlay: true);
        }
    }

    [RelayCommand]
    public void OpenFolder()
    {
        string? folder = _fileDialogService.PickFolder();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            ImportAndPlayPaths([folder], autoPlay: true);
        }
    }

    [RelayCommand]
    private async Task JumpToLyricAsync(LyricLine? line)
    {
        if (line == null || CurrentTrack == null)
            return;

        TrackItem track = CurrentTrack;
        if (!_audioEngine.IsLoaded)
        {
            await Task.Run(() => _audioEngine.LoadAndPlay(track.FilePath, autoPlay: true, track.SampleRate, track.BitsPerSample));
        }

        PositionTime = line.Time;
        PositionSeconds = line.Time.TotalSeconds;
        UpdateLyricsForPosition(line.Time, forceNotify: true);
        await _audioEngine.SeekAsync(line.Time);
    }

    [RelayCommand]
    private void MinimizeToTray()
    {
        MinimizeToTrayRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ExitApplication()
    {
        ExitApplicationRequested?.Invoke(this, EventArgs.Empty);
    }

    public void OnTrackRemoved(TrackItem removed)
    {
        if (ReferenceEquals(CurrentTrack, removed))
        {
            _ = _audioEngine.StopAndUnloadAsync();
            CurrentTrack = null;
            CurrentCover = null;
            PositionSeconds = 0;
            DurationSeconds = 1;
            PositionTime = TimeSpan.Zero;
            DurationTime = TimeSpan.Zero;
            RefreshEmptyLyrics();
        }
    }

    public void OnPlaylistCleared()
    {
        _ = _audioEngine.StopAndUnloadAsync();
        CurrentTrack = null;
        CurrentCover = null;
        PositionSeconds = 0;
        DurationSeconds = 1;
        PositionTime = TimeSpan.Zero;
        DurationTime = TimeSpan.Zero;
        RefreshEmptyLyrics();
    }

    partial void OnVolumeChanged(double value)
    {
        double clamped = Math.Clamp(value, 0.0, 1.0);
        if (Math.Abs(clamped - value) > 0.0001)
        {
            Volume = clamped;
            return;
        }

        _audioEngine.Volume = clamped;
        if (clamped > 0.005 && IsMuted)
        {
            IsMuted = false;
        }
    }

    partial void OnPlaybackModeChanged(PlaybackMode value)
    {
        OnPropertyChanged(nameof(LoopModeTooltip));
    }

    private async Task PrepareTrackPresentationAsync(TrackItem track, CancellationToken cancellationToken)
    {
        CurrentTrack = track;
        DurationTime = track.Duration;
        DurationSeconds = Math.Max(1.0, track.Duration.TotalSeconds);
        PositionTime = TimeSpan.Zero;
        PositionSeconds = 0;

        (ImageSource? cover, IReadOnlyList<LyricLine> lyrics) = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ImageSource? loadedCover = _metadataService.ReadAlbumCover(track.FilePath);
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<LyricLine> loadedLyrics = _lrcParserService.LoadLyricsForTrack(
                track.FilePath,
                track.Title,
                track.Artist,
                track.Duration);
            return (loadedCover, loadedLyrics);
        }, cancellationToken);

        if (cancellationToken.IsCancellationRequested || !ReferenceEquals(CurrentTrack, track))
            return;

        CurrentCover = cover;
        _lyrics = lyrics;
        TimedLyrics = _lyrics;
        _activeLyricIndex = -1;
        ActiveTimedLyricIndex = -1;
        _lyricsInitializedForTrack = false;
        HasTimedLyrics = _lyrics.Count > 0;
        TimeSpan syncPos = _audioEngine.IsLoaded ? _audioEngine.CurrentTime : TimeSpan.Zero;
        UpdateLyricsForPosition(syncPos, forceNotify: false);

        _trayIconService.UpdateTooltip($"Watchi M - {track.DisplayTitle}");
    }

    private void OnProgressTick(object? sender, EventArgs e)
    {
        if (!_audioEngine.IsLoaded)
            return;

        TimeSpan total = _audioEngine.TotalTime;
        if (total > TimeSpan.Zero && Math.Abs(total.TotalSeconds - DurationSeconds) > 0.25)
        {
            DurationTime = total;
            DurationSeconds = Math.Max(1.0, total.TotalSeconds);
        }

        if (!_audioEngine.IsPlaying || _isScrubbing)
            return;

        TimeSpan pos = _audioEngine.CurrentTime;
        double posSec = Math.Clamp(pos.TotalSeconds, 0, Math.Max(1.0, DurationSeconds));
        _isUpdatingPositionFromEngine = true;
        try
        {
            PositionTime = pos;
            PositionSeconds = posSec;
        }
        finally
        {
            _isUpdatingPositionFromEngine = false;
        }
        UpdateLyricsForPosition(pos, forceNotify: false);
    }

    private void UpdateLyricsForPosition(TimeSpan position, bool forceNotify = false)
    {
        if (_lyrics.Count == 0)
        {
            if (_lyricsInitializedForTrack && !forceNotify)
                return;

            _lyricsInitializedForTrack = true;
            if (CurrentTrack != null)
            {
                Prev2Lyric = null;
                PreviousLyric = null;
                CurrentLyric = null;
                NextLyric = null;
                Next2Lyric = null;
                Prev2LyricText = string.Empty;
                PreviousLyricText = CurrentTrack.DisplayArtist;
                CurrentLyricText = CurrentTrack.DisplayTitle;
                NextLyricText = "暂无歌词（可拖入 .lrc 歌词文件）";
                Next2LyricText = string.Empty;
            }
            else
            {
                RefreshEmptyLyrics();
            }
            return;
        }

        int idx = LrcParserService.FindActiveLineIndex(_lyrics, position);
        if (_lyricsInitializedForTrack && idx == _activeLyricIndex && !forceNotify)
            return;

        bool lineChanged = _lyricsInitializedForTrack && idx != _activeLyricIndex;
        _activeLyricIndex = idx;
        ActiveTimedLyricIndex = idx;
        _lyricsInitializedForTrack = true;

        if (idx < 0)
        {
            Prev2Lyric = null;
            PreviousLyric = null;
            CurrentLyric = null;
            NextLyric = _lyrics[0];
            Next2Lyric = _lyrics.Count > 1 ? _lyrics[1] : null;
            Prev2LyricText = string.Empty;
            PreviousLyricText = CurrentTrack?.DisplayArtist ?? string.Empty;
            CurrentLyricText = CurrentTrack?.DisplayTitle ?? string.Empty;
            NextLyricText = _lyrics[0].Text;
            Next2LyricText = Next2Lyric?.Text ?? string.Empty;
        }
        else
        {
            Prev2Lyric = idx > 1 ? _lyrics[idx - 2] : null;
            PreviousLyric = idx > 0 ? _lyrics[idx - 1] : null;
            CurrentLyric = _lyrics[idx];
            NextLyric = idx + 1 < _lyrics.Count ? _lyrics[idx + 1] : null;
            Next2Lyric = idx + 2 < _lyrics.Count ? _lyrics[idx + 2] : null;

            Prev2LyricText = Prev2Lyric?.Text ?? string.Empty;
            PreviousLyricText = PreviousLyric?.Text ?? string.Empty;
            CurrentLyricText = CurrentLyric.Text;
            NextLyricText = NextLyric?.Text ?? string.Empty;
            Next2LyricText = Next2Lyric?.Text ?? string.Empty;
        }

        if (lineChanged || forceNotify)
        {
            LyricChangeToken++;
        }
    }

    private void RefreshEmptyLyrics()
    {
        _lyrics = Array.Empty<LyricLine>();
        TimedLyrics = _lyrics;
        _activeLyricIndex = -1;
        ActiveTimedLyricIndex = -1;
        HasTimedLyrics = false;
        Prev2Lyric = null;
        PreviousLyric = null;
        CurrentLyric = null;
        NextLyric = null;
        Next2Lyric = null;
        Prev2LyricText = string.Empty;
        PreviousLyricText = "Watchi M";
        CurrentLyricText = "拖入音乐文件或文件夹开始聆听";
        NextLyricText = string.Empty;
        Next2LyricText = string.Empty;
        _trayIconService.UpdateTooltip("Watchi M - 桌面悬浮音乐播放器");
    }

    private void OnAudioPlaybackStateChanged(object? sender, bool playing)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => IsPlaying = playing);
    }

    private void OnAudioTrackEnded(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            TrackItem? next = _playlistService.GetNextTrack(PlaybackMode, IsShuffleEnabled, isAutoAdvance: true);
            if (next != null)
            {
                PlayTrack(next);
            }
            else
            {
                IsPlaying = false;
                PositionTime = TimeSpan.Zero;
                PositionSeconds = 0;
            }
        });
    }

    private void OnAudioStatusMessageRaised(object? sender, string message)
    {
        Application.Current?.Dispatcher.BeginInvoke(() => ShowNotification(message));
    }

    private void ShowNotification(string message)
    {
        StatusNotification = message;
        _trayIconService.ShowBalloon("Watchi M 音频提示", message);
    }

    public void Dispose()
    {
        _trackSwitchCts?.Cancel();
        _trackSwitchCts?.Dispose();
        _progressTimer.Stop();
        _progressTimer.Tick -= OnProgressTick;
        _audioEngine.PlaybackStateChanged -= OnAudioPlaybackStateChanged;
        _audioEngine.TrackEnded -= OnAudioTrackEnded;
        _audioEngine.StatusMessageRaised -= OnAudioStatusMessageRaised;
    }
}