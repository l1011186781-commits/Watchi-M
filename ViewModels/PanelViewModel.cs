using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WatchiM.Audio;
using WatchiM.Models;
using WatchiM.Services;
using Application = System.Windows.Application;

namespace WatchiM.ViewModels;

/// <summary>
/// ViewModel for the independent translucent floating management window (Playlist + EQ & Output).
/// </summary>
public partial class PanelViewModel : ObservableObject, IDisposable
{
    private readonly AudioEngine _audioEngine;
    private readonly PlaylistService _playlistService;
    private readonly MainViewModel _mainViewModel;
    private readonly FileDialogService _fileDialogService;
    private bool _suppressDeviceSync;

    public ObservableCollection<TrackItem> Tracks => _playlistService.Tracks;
    public MainViewModel Player => _mainViewModel;
    public ObservableCollection<AudioDeviceInfo> OutputDevices { get; } = [];
    public ObservableCollection<EqualizerBand> EqualizerBands { get; } = [];
    public IReadOnlyList<EqualizerPreset> Presets { get; } = EqualizerPreset.CreateDefaults();

    [ObservableProperty]
    private int _selectedTabIndex;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private AudioDeviceInfo? _selectedDevice;

    [ObservableProperty]
    private bool _useExclusiveMode;

    [ObservableProperty]
    private string _pipelineStatusText = "待机 · WASAPI 共享";

    [ObservableProperty]
    private bool _isEqualizerEnabled = true;

    [ObservableProperty]
    private bool _isSoftLimiterEnabled = true;

    [ObservableProperty]
    private double _vinylSecondsPerRevolution = 8.0;

    [ObservableProperty]
    private string _activePresetName = "原声";

    public string TrackCountText => $"共 {Tracks.Count} 首";

    public PanelViewModel(
        AudioEngine audioEngine,
        PlaylistService playlistService,
        MainViewModel mainViewModel,
        FileDialogService fileDialogService)
    {
        _audioEngine = audioEngine;
        _playlistService = playlistService;
        _mainViewModel = mainViewModel;
        _fileDialogService = fileDialogService;

        for (int i = 0; i < 10; i++)
        {
            EqualizerBands.Add(new EqualizerBand
            {
                Index = i,
                Frequency = EqualizerSampleProvider.BandFrequencies[i],
                Label = EqualizerSampleProvider.BandLabels[i],
                GainChangedCallback = OnBandGainChanged
            });
        }

        _playlistService.Tracks.CollectionChanged += OnTracksCollectionChanged;
        _audioEngine.PipelineStatusChanged += OnPipelineStatusChanged;
        _mainViewModel.PropertyChanged += OnMainViewModelPropertyChanged;
    }

    public void InitializeFromSettings(AppSettings settings)
    {
        _suppressDeviceSync = true;
        try
        {
            IsPinned = settings.IsPanelPinned;
            UseExclusiveMode = settings.UseExclusiveMode;
            IsEqualizerEnabled = settings.IsEqualizerEnabled;
            IsSoftLimiterEnabled = settings.IsSoftLimiterEnabled;
            VinylSecondsPerRevolution = settings.VinylSecondsPerRevolution;

            for (int i = 0; i < 10 && i < settings.EqualizerGains.Length; i++)
            {
                EqualizerBands[i].GainDb = Math.Clamp(settings.EqualizerGains[i], -12.0, 12.0);
            }

            SyncActivePresetFromGains();
            RefreshDevicesInternal(settings.AudioDeviceId);
            UpdatePipelineText(null);
        }
        finally
        {
            _suppressDeviceSync = false;
        }
    }

    public double[] ExportEqualizerGains()
        => EqualizerBands.Select(b => b.GainDb).ToArray();

    [RelayCommand]
    private void SelectTab(string indexStr)
    {
        if (int.TryParse(indexStr, out int idx))
        {
            SelectedTabIndex = idx;
        }
    }

    [RelayCommand]
    private void TogglePin()
    {
        IsPinned = !IsPinned;
    }

    partial void OnIsPinnedChanged(bool value)
    {
        _ = value;
        _mainViewModel.RequestPersistState();
    }

    [RelayCommand]
    private void AddFiles()
    {
        string[]? files = _fileDialogService.PickAudioFiles();
        if (files != null && files.Length > 0)
        {
            bool shouldAutoPlay = _mainViewModel.CurrentTrack == null;
            _mainViewModel.ImportAndPlayPaths(files, autoPlay: shouldAutoPlay);
        }
    }

    [RelayCommand]
    private void AddFolder()
    {
        string? folder = _fileDialogService.PickFolder();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            bool shouldAutoPlay = _mainViewModel.CurrentTrack == null;
            _mainViewModel.ImportAndPlayPaths([folder], autoPlay: shouldAutoPlay);
        }
    }

    [RelayCommand]
    private void ClearPlaylist()
    {
        _playlistService.Clear();
        _mainViewModel.OnPlaylistCleared();
    }

    [RelayCommand]
    private void PlayTrack(TrackItem? track)
    {
        if (track != null)
        {
            _mainViewModel.PlayTrack(track);
        }
    }

    [RelayCommand]
    private void RemoveTrack(TrackItem? track)
    {
        if (track == null)
            return;

        _mainViewModel.OnTrackRemoved(track);
        _playlistService.RemoveTrack(track);
    }

    [RelayCommand]
    private void OpenTrackFolder(TrackItem? track)
    {
        if (track == null || !File.Exists(track.FilePath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{track.FilePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        RefreshDevicesInternal(SelectedDevice?.Id);
    }

    [RelayCommand]
    private void ApplyPreset(EqualizerPreset? preset)
    {
        if (preset == null)
            return;

        _suppressDeviceSync = true;
        try
        {
            for (int i = 0; i < 10 && i < preset.Gains.Length; i++)
            {
                EqualizerBands[i].GainDb = preset.Gains[i];
            }
        }
        finally
        {
            _suppressDeviceSync = false;
        }

        SetActivePreset(preset.Name);
    }

    [RelayCommand]
    private void ResetEqualizer()
    {
        _suppressDeviceSync = true;
        try
        {
            foreach (var band in EqualizerBands)
            {
                band.GainDb = 0.0;
            }
        }
        finally
        {
            _suppressDeviceSync = false;
        }

        SetActivePreset("原声");
    }

    private void SetActivePreset(string name)
    {
        ActivePresetName = name;
        foreach (var p in Presets)
        {
            p.IsActive = string.Equals(p.Name, name, StringComparison.Ordinal);
        }
    }

    private void SyncActivePresetFromGains()
    {
        foreach (var p in Presets)
        {
            bool match = true;
            for (int i = 0; i < 10; i++)
            {
                if (Math.Abs(EqualizerBands[i].GainDb - p.Gains[i]) > 0.05)
                {
                    match = false;
                    break;
                }
            }

            if (match)
            {
                SetActivePreset(p.Name);
                return;
            }
        }

        SetActivePreset("自定义");
    }

    private void RefreshDevicesInternal(string? preferredDeviceId)
    {
        _suppressDeviceSync = true;
        try
        {
            IReadOnlyList<AudioDeviceInfo> devices = WasapiDeviceEnumerator.GetOutputDevices();
            OutputDevices.Clear();
            foreach (var d in devices)
            {
                OutputDevices.Add(d);
            }

            AudioDeviceInfo? match = null;
            if (!string.IsNullOrWhiteSpace(preferredDeviceId))
            {
                match = OutputDevices.FirstOrDefault(
                    d => string.Equals(d.Id, preferredDeviceId, StringComparison.OrdinalIgnoreCase));
            }
            match ??= OutputDevices.FirstOrDefault(d => d.IsDefault) ?? OutputDevices.FirstOrDefault();
            SelectedDevice = match;
        }
        finally
        {
            _suppressDeviceSync = false;
        }
    }

    partial void OnSelectedDeviceChanged(AudioDeviceInfo? value)
    {
        if (_suppressDeviceSync || value == null)
            return;

        _audioEngine.SwitchOutputConfiguration(value.Id, UseExclusiveMode);
    }

    partial void OnUseExclusiveModeChanged(bool value)
    {
        if (_suppressDeviceSync)
            return;

        _audioEngine.SwitchOutputConfiguration(SelectedDevice?.Id, value);
    }

    partial void OnIsEqualizerEnabledChanged(bool value)
    {
        _audioEngine.IsEqualizerEnabled = value;
    }

    partial void OnIsSoftLimiterEnabledChanged(bool value)
    {
        _audioEngine.IsSoftLimiterEnabled = value;
    }

    partial void OnVinylSecondsPerRevolutionChanged(double value)
    {
        double clamped = Math.Clamp(value, 4.0, 16.0);
        if (Math.Abs(_mainViewModel.VinylSecondsPerRevolution - clamped) > 0.01)
        {
            _mainViewModel.VinylSecondsPerRevolution = clamped;
        }
    }

    private void OnMainViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.VinylSecondsPerRevolution))
        {
            VinylSecondsPerRevolution = _mainViewModel.VinylSecondsPerRevolution;
        }
    }

    private void OnBandGainChanged(int index, double gainDb)
    {
        _audioEngine.SetBandGain(index, gainDb);
        if (!_suppressDeviceSync)
        {
            SyncActivePresetFromGains();
        }
    }

    private void OnTracksCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(TrackCountText));
    }

    private void OnPipelineStatusChanged(object? sender, AudioPipelineStatus status)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            // Keep radio state synchronized if WASAPI Exclusive fell back to Shared.
            if (UseExclusiveMode != _audioEngine.UseExclusiveMode)
            {
                _suppressDeviceSync = true;
                UseExclusiveMode = _audioEngine.UseExclusiveMode;
                _suppressDeviceSync = false;
            }
            UpdatePipelineText(status);
        });
    }

    private void UpdatePipelineText(AudioPipelineStatus? status)
    {
        if (status != null)
        {
            PipelineStatusText = status.Summary;
            return;
        }

        PipelineStatusText = UseExclusiveMode ? "待机 · WASAPI 独占" : "待机 · WASAPI 共享";
    }

    public void Dispose()
    {
        _playlistService.Tracks.CollectionChanged -= OnTracksCollectionChanged;
        _audioEngine.PipelineStatusChanged -= OnPipelineStatusChanged;
        _mainViewModel.PropertyChanged -= OnMainViewModelPropertyChanged;
    }
}