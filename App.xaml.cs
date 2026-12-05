using System.Text;
using System.Windows;
using WatchiM.Audio;
using WatchiM.Models;
using WatchiM.Services;
using WatchiM.ViewModels;
using WatchiM.Views;
using Application = System.Windows.Application;

namespace WatchiM;

/// <summary>
/// Application composition root, service lifecycle, and persistence coordinator.
/// </summary>
public partial class App : Application
{
    private AudioEngine? _audioEngine;
    private SettingsService? _settingsService;
    private MusicLibraryService? _musicLibraryService;
    private TrayIconService? _trayIconService;
    private MainViewModel? _mainViewModel;
    private PanelViewModel? _panelViewModel;
    private LibraryViewModel? _libraryViewModel;
    private MainWindow? _mainWindow;
    private PanelWindow? _panelWindow;
    private bool _isShuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Enable legacy Windows codepages (GBK / GB2312 / GB18030) for .lrc lyric files.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        _settingsService = new SettingsService();
        AppSettings settings = _settingsService.Load();

        var metadataService = new MetadataService();
        var lrcParserService = new LrcParserService(metadataService);
        var fileDialogService = new FileDialogService();
        var playlistService = new PlaylistService(metadataService);
        var themeService = new ThemeService();
        _musicLibraryService = new MusicLibraryService(metadataService);

        _audioEngine = new AudioEngine();
        _trayIconService = new TrayIconService();

        _mainViewModel = new MainViewModel(
            _audioEngine,
            playlistService,
            metadataService,
            lrcParserService,
            fileDialogService,
            _trayIconService,
            themeService);

        _panelViewModel = new PanelViewModel(
            _audioEngine,
            playlistService,
            _mainViewModel,
            fileDialogService);

        _libraryViewModel = new LibraryViewModel(
            _musicLibraryService,
            fileDialogService,
            playlistService,
            _mainViewModel,
            _panelViewModel);

        _mainViewModel.InitializeFromSettings(settings);
        _panelViewModel.InitializeFromSettings(settings);
        _libraryViewModel.Initialize();

        _mainWindow = new MainWindow(_mainViewModel, _libraryViewModel, themeService);
        double initialW = 796 * _mainViewModel.PlayerScale;
        double initialH = 316 * _mainViewModel.PlayerScale;
        (double left, double top) = _mainViewModel.GetPreferredWindowPosition(
            forLibrary: false,
            initialW,
            initialH);
        _mainWindow.Left = left;
        _mainWindow.Top = top;
        _mainWindow.InitializeSavedPosition(left, top);

        _panelWindow = new PanelWindow(_panelViewModel, _mainViewModel, themeService);

        WireEvents();

        MainWindow = _mainWindow;
        _mainWindow.Show();

        if (e.Args.Length > 0)
        {
            _mainViewModel.ImportAndPlayPaths(e.Args, autoPlay: true);
        }
    }

    private void WireEvents()
    {
        if (_mainWindow == null || _panelWindow == null || _mainViewModel == null || _trayIconService == null)
            return;

        _mainViewModel.TogglePanelRequested += (_, _) => ToggleFloatingPanel();
        _mainViewModel.MinimizeToTrayRequested += (_, _) => MinimizeToTray();
        _mainViewModel.ExitApplicationRequested += (_, _) => ShutdownGracefully();
        _mainViewModel.PersistStateRequested += (_, _) => SaveSettingsSnapshot();
        _mainWindow.HostLocationOrSizeChanged += (_, _) => _panelWindow.SyncPositionWithOwner(_mainWindow);
        _mainWindow.PersistPositionRequested += (_, _) => SaveSettingsSnapshot();

        _trayIconService.ToggleWindowRequested += (_, _) => Dispatcher.Invoke(ToggleMainWindow);
        _trayIconService.OpenFilesRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            EnsureMainWindowVisible();
            _mainViewModel.OpenFiles();
        });
        _trayIconService.OpenFolderRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            EnsureMainWindowVisible();
            _mainViewModel.OpenFolder();
        });
        _trayIconService.OpenPanelRequested += (_, _) => Dispatcher.Invoke(() =>
        {
            EnsureMainWindowVisible();
            _panelWindow.ShowWithFade(_mainWindow);
        });
        _trayIconService.ToggleTopmostRequested += (_, _) => Dispatcher.Invoke(() => _mainViewModel.ToggleTopmost());
        _trayIconService.MinimizeToTrayRequested += (_, _) => Dispatcher.Invoke(MinimizeToTray);
        _trayIconService.ExitRequested += (_, _) => Dispatcher.Invoke(ShutdownGracefully);

        SessionEnding += (_, _) => SaveSettingsAndDispose();
    }

    private void ToggleFloatingPanel()
    {
        if (_mainWindow == null || _panelWindow == null)
            return;

        if (_panelWindow.IsVisible)
        {
            _panelWindow.HideWithFade();
        }
        else
        {
            _panelWindow.ShowWithFade(_mainWindow);
        }
    }

    private void ToggleMainWindow()
    {
        if (_mainWindow == null)
            return;

        if (_mainWindow.IsVisible)
        {
            MinimizeToTray();
        }
        else
        {
            EnsureMainWindowVisible();
        }
    }

    private void EnsureMainWindowVisible()
    {
        if (_mainWindow == null)
            return;

        if (!_mainWindow.IsVisible)
        {
            _mainWindow.Show();
        }
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

    private void MinimizeToTray()
    {
        _panelWindow?.HideWithFade();
        _mainWindow?.Hide();
    }

    private void ShutdownGracefully()
    {
        if (_isShuttingDown)
            return;

        _isShuttingDown = true;
        SaveSettingsAndDispose();
        _mainWindow?.AllowShutdownClose();
        _panelWindow?.Close();
        _mainWindow?.Close();
        Shutdown();
    }

    private void SaveSettingsSnapshot()
    {
        if (_settingsService != null && _mainViewModel != null && _panelViewModel != null && _mainWindow != null)
        {
            AppSettings snapshot = _mainViewModel.ExportSettings(
                _panelViewModel.IsPinned,
                _panelViewModel.ExportEqualizerGains(),
                _panelViewModel.ExportCustomPresets(),
                _panelViewModel.PanelWindowLeft,
                _panelViewModel.PanelWindowTop);
            _ = _settingsService.SaveAsync(snapshot);
        }
    }

    private void SaveSettingsAndDispose()
    {
        if (_settingsService != null && _mainViewModel != null && _panelViewModel != null && _mainWindow != null)
        {
            AppSettings snapshot = _mainViewModel.ExportSettings(
                _panelViewModel.IsPinned,
                _panelViewModel.ExportEqualizerGains(),
                _panelViewModel.ExportCustomPresets(),
                _panelViewModel.PanelWindowLeft,
                _panelViewModel.PanelWindowTop);
            _settingsService.Save(snapshot);
        }
        _musicLibraryService?.Save();
        _mainViewModel?.Dispose();
        _panelViewModel?.Dispose();
        _audioEngine?.Dispose();
        _trayIconService?.Dispose();
    }
}