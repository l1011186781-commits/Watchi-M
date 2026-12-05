using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using WatchiM.Models;

namespace WatchiM.Audio;

/// <summary>
/// Encapsulates the full audio decoding, DSP chain, and WASAPI Shared/Exclusive output engine.
/// Pipeline: Decoder -> 32-bit Float -> 10-Band BiQuad EQ -> Soft Limiter -> Volume -> Output Adapter -> WasapiOut
/// </summary>
public sealed class AudioEngine : IDisposable
{
    private sealed class SeekableDecoderProvider : ISampleProvider
    {
        private readonly DecodedAudioStream _decoded;
        private long _pendingSeekTicks = -1;
        private long _lastTimeTicks;

        public SeekableDecoderProvider(DecodedAudioStream decoded, TimeSpan initialPosition)
        {
            _decoded = decoded;
            _lastTimeTicks = Math.Max(0, initialPosition.Ticks);
        }

        public WaveFormat WaveFormat => _decoded.SampleProvider.WaveFormat;

        public bool HasPendingSeek => Interlocked.Read(ref _pendingSeekTicks) >= 0;

        public TimeSpan LastKnownTime => TimeSpan.FromTicks(Interlocked.Read(ref _lastTimeTicks));

        public void RequestSeek(TimeSpan target)
        {
            long ticks = Math.Max(0, target.Ticks);
            Interlocked.Exchange(ref _pendingSeekTicks, ticks);
            Interlocked.Exchange(ref _lastTimeTicks, ticks);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            long seekTicks = Interlocked.Exchange(ref _pendingSeekTicks, -1);
            if (seekTicks >= 0)
            {
                try
                {
                    _decoded.Reader.CurrentTime = TimeSpan.FromTicks(seekTicks);
                }
                catch
                {
                    // Ignore transient seek errors near EOF.
                }
            }

            int read = _decoded.SampleProvider.Read(buffer, offset, count);
            if (Interlocked.Read(ref _pendingSeekTicks) < 0)
            {
                try
                {
                    Interlocked.Exchange(ref _lastTimeTicks, Math.Max(0, _decoded.Reader.CurrentTime.Ticks));
                }
                catch
                {
                    // Keep last known position if reader is disposing.
                }
            }

            return read;
        }
    }

    private readonly object _syncLock = new();
    private readonly double[] _eqGains = new double[10];

    private SeekableDecoderProvider? _decoderProvider;
    private DecodedAudioStream? _decodedStream;
    private EqualizerSampleProvider? _equalizer;
    private SoftLimiterSampleProvider? _softLimiter;
    private VolumeSampleProvider? _volumeProvider;
    private WasapiOut? _wasapiOut;
    private TimeSpan _cachedTotalTime;

    private string? _currentFilePath;
    private string? _selectedDeviceId;
    private bool _useExclusiveMode;
    private bool _isExclusiveActuallyActive;
    private bool _isEqEnabled = true;
    private bool _isSoftLimiterEnabled = true;
    private float _volume = 0.8f;
    private volatile bool _isPlayingCached;
    private volatile bool _isLoadedCached;
    private volatile bool _suppressPlaybackStopped;
    private volatile bool _disposed;
    private long _clockAnchorMediaTicks;
    private long _clockAnchorHwSecBits;
    private long _hwAvgBytesPerSec;
    private volatile bool _hwClockBroken;

    public event EventHandler? TrackEnded;
    public event EventHandler<bool>? PlaybackStateChanged;
    public event EventHandler<AudioPipelineStatus>? PipelineStatusChanged;
    public event EventHandler<string>? StatusMessageRaised;

    public bool IsPlaying => _isPlayingCached;

    public bool IsLoaded => _isLoadedCached;

    public TimeSpan CurrentTime
    {
        get
        {
            SeekableDecoderProvider? decoder = _decoderProvider;
            WasapiOut? output = _wasapiOut;
            if (decoder == null)
                return TimeSpan.Zero;

            TimeSpan decoderTime = decoder.LastKnownTime;
            long avgBytes = Interlocked.Read(ref _hwAvgBytesPerSec);
            if (output == null || avgBytes <= 0 || _hwClockBroken)
                return decoderTime;

            long anchorTicks = Interlocked.Read(ref _clockAnchorMediaTicks);
            TimeSpan anchorTime = TimeSpan.FromTicks(anchorTicks);
            if (decoder.HasPendingSeek)
                return anchorTime;

            try
            {
                long hwBytes = output.GetPosition();
                if (hwBytes <= 0)
                {
                    // If driver clock stays at 0 even after >500ms decoded ahead while playing, fall back to decoder clock.
                    if (_isPlayingCached && (decoderTime - anchorTime) > TimeSpan.FromMilliseconds(500))
                    {
                        _hwClockBroken = true;
                        return decoderTime;
                    }
                    return anchorTime;
                }

                double hwSec = (double)hwBytes / avgBytes;
                double anchorHwSec = BitConverter.Int64BitsToDouble(Interlocked.Read(ref _clockAnchorHwSecBits));
                double elapsedSinceAnchor = Math.Max(0.0, hwSec - anchorHwSec);
                TimeSpan hwSynced = anchorTime + TimeSpan.FromSeconds(elapsedSinceAnchor);
                TimeSpan total = _cachedTotalTime;
                if (total > TimeSpan.Zero && hwSynced > total)
                {
                    hwSynced = total;
                }
                return hwSynced;
            }
            catch
            {
                _hwClockBroken = true;
                return decoderTime;
            }
        }
    }

    public TimeSpan TotalTime => _cachedTotalTime;

    public double Volume
    {
        get => _volume;
        set
        {
            float clamped = Math.Clamp((float)value, 0f, 1f);
            _volume = clamped;
            if (_volumeProvider != null)
            {
                _volumeProvider.Volume = clamped;
            }
        }
    }

    public bool IsEqualizerEnabled
    {
        get => _isEqEnabled;
        set
        {
            _isEqEnabled = value;
            if (_equalizer != null)
            {
                _equalizer.IsEnabled = value;
            }
        }
    }

    public bool IsSoftLimiterEnabled
    {
        get => _isSoftLimiterEnabled;
        set
        {
            _isSoftLimiterEnabled = value;
            if (_softLimiter != null)
            {
                _softLimiter.IsEnabled = value;
            }
        }
    }

    public bool UseExclusiveMode => _useExclusiveMode;
    public bool IsExclusiveActuallyActive => _isExclusiveActuallyActive;
    public string? SelectedDeviceId => _selectedDeviceId;

    public void ConfigureAudioSettings(
        string? deviceId,
        bool useExclusiveMode,
        bool isEqEnabled,
        IReadOnlyList<double> eqGains,
        bool isSoftLimiterEnabled,
        double volume)
    {
        _selectedDeviceId = deviceId;
        _useExclusiveMode = useExclusiveMode;
        _isEqEnabled = isEqEnabled;
        _isSoftLimiterEnabled = isSoftLimiterEnabled;
        _volume = Math.Clamp((float)volume, 0f, 1f);

        for (int i = 0; i < 10 && i < eqGains.Count; i++)
        {
            _eqGains[i] = Math.Clamp(eqGains[i], -12.0, 12.0);
        }

        if (_equalizer != null)
        {
            _equalizer.IsEnabled = _isEqEnabled;
            _equalizer.UpdateAllBands(_eqGains);
        }
        if (_softLimiter != null)
        {
            _softLimiter.IsEnabled = _isSoftLimiterEnabled;
        }
        if (_volumeProvider != null)
        {
            _volumeProvider.Volume = _volume;
        }
    }

    public void SetBandGain(int bandIndex, double gainDb)
    {
        if (bandIndex < 0 || bandIndex >= 10)
            return;

        double clamped = Math.Clamp(gainDb, -12.0, 12.0);
        _eqGains[bandIndex] = clamped;
        _equalizer?.UpdateBandGain(bandIndex, clamped);
    }

    public void LoadAndPlay(string filePath, bool autoPlay = true, int knownSampleRate = 0, int knownBitsPerSample = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                ReleaseOutputAndStreamLocked();
                _currentFilePath = filePath;
                InitializePipelineLocked(filePath, TimeSpan.Zero, autoPlay, knownSampleRate, knownBitsPerSample);
            }
        });
    }

    public void SwitchOutputConfiguration(string? deviceId, bool useExclusiveMode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                _selectedDeviceId = deviceId;
                _useExclusiveMode = useExclusiveMode;

                if (_decodedStream == null || string.IsNullOrWhiteSpace(_currentFilePath))
                {
                    _isExclusiveActuallyActive = false;
                    PublishStatusLocked(null, null);
                    return;
                }

                bool wasPlaying = _wasapiOut?.PlaybackState == PlaybackState.Playing;
                TimeSpan position = CurrentTime;

                string path = _currentFilePath;
                ReleaseOutputAndStreamLocked();
                InitializePipelineLocked(path, position, wasPlaying);
            }
        });
    }

    public void Play()
    {
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                if (_wasapiOut == null)
                    return;

                _wasapiOut.Play();
                _isPlayingCached = true;
                PlaybackStateChanged?.Invoke(this, true);
            }
        });
    }

    public void Pause()
    {
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                if (_wasapiOut == null)
                    return;

                _wasapiOut.Pause();
                _isPlayingCached = false;
                PlaybackStateChanged?.Invoke(this, false);
            }
        });
    }

    public void TogglePlayPause()
    {
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                if (_wasapiOut == null)
                    return;

                if (_wasapiOut.PlaybackState == PlaybackState.Playing)
                {
                    _wasapiOut.Pause();
                    _isPlayingCached = false;
                    PlaybackStateChanged?.Invoke(this, false);
                }
                else
                {
                    _wasapiOut.Play();
                    _isPlayingCached = true;
                    PlaybackStateChanged?.Invoke(this, true);
                }
            }
        });
    }

    public void Seek(TimeSpan position)
    {
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                if (_decodedStream == null || _decoderProvider == null)
                    return;

                TimeSpan total = _cachedTotalTime;
                TimeSpan maxSeek = total > TimeSpan.FromMilliseconds(250)
                    ? total - TimeSpan.FromMilliseconds(250)
                    : TimeSpan.Zero;
                TimeSpan target = position < TimeSpan.Zero
                    ? TimeSpan.Zero
                    : (total > TimeSpan.Zero && position > maxSeek ? maxSeek : position);

                if ((_wasapiOut?.PlaybackState == PlaybackState.Stopped || _wasapiOut?.PlaybackState == PlaybackState.Paused)
                    && !string.IsNullOrWhiteSpace(_currentFilePath))
                {
                    string path = _currentFilePath;
                    ReleaseOutputAndStreamLocked();
                    InitializePipelineLocked(path, target, autoPlay: false);
                    return;
                }

                // Execute decoder reposition exclusively on the audio render thread to prevent COM apartment deadlocks,
                // and re-anchor hardware clock accounting for remaining queued buffer frames (~25-30ms).
                double hwSecNow = 0.0;
                long avgBytes = Interlocked.Read(ref _hwAvgBytesPerSec);
                if (_wasapiOut != null && avgBytes > 0 && !_hwClockBroken)
                {
                    try
                    {
                        hwSecNow = (double)_wasapiOut.GetPosition() / avgBytes;
                    }
                    catch
                    {
                        _hwClockBroken = true;
                    }
                }
                double bufferTailSec = _isExclusiveActuallyActive ? 0.025 : 0.030;
                Interlocked.Exchange(ref _clockAnchorMediaTicks, target.Ticks);
                Interlocked.Exchange(ref _clockAnchorHwSecBits, BitConverter.DoubleToInt64Bits(hwSecNow + bufferTailSec));

                _decoderProvider.RequestSeek(target);
            }
        });
    }

    public void StopAndUnload()
    {
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                _currentFilePath = null;
                ReleaseOutputAndStreamLocked();
                _isExclusiveActuallyActive = false;
                _isPlayingCached = false;
                PlaybackStateChanged?.Invoke(this, false);
                PublishStatusLocked(null, null);
            }
        });
    }

    private static void RunOnMta(Action action)
    {
        // Keep all MediaFoundationReader & WasapiOut COM calls in MTA so PlayThread never deadlocks marshaling back to STA.
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            action();
            return;
        }

        Task.Run(action).GetAwaiter().GetResult();
    }

    private void InitializePipelineLocked(string filePath, TimeSpan startPosition, bool autoPlay, int knownSampleRate = 0, int knownBitsPerSample = 0)
    {
        DecodedAudioStream decoded = AudioDecoderFactory.Open(filePath, knownSampleRate, knownBitsPerSample);
        TimeSpan total = TimeSpan.Zero;
        try { total = decoded.Reader.TotalTime; } catch { }
        _cachedTotalTime = total;

        TimeSpan clampedStart = TimeSpan.Zero;
        if (startPosition > TimeSpan.Zero && (total <= TimeSpan.Zero || startPosition < total))
        {
            clampedStart = startPosition;
        }

        // Strict DSP chain order (audio-thread seekable decoder wrapper -> EQ -> Soft Limiter -> Volume):
        var decoderProvider = new SeekableDecoderProvider(decoded, clampedStart);
        if (clampedStart > TimeSpan.Zero)
        {
            decoderProvider.RequestSeek(clampedStart);
        }
        var eq = new EqualizerSampleProvider(decoderProvider, _eqGains, _isEqEnabled);
        var limiter = new SoftLimiterSampleProvider(eq, _isSoftLimiterEnabled);
        var volume = new VolumeSampleProvider(limiter) { Volume = _volume };

        _decoderProvider = decoderProvider;
        _decodedStream = decoded;
        _equalizer = eq;
        _softLimiter = limiter;
        _volumeProvider = volume;

        MMDevice? device = WasapiDeviceEnumerator.ResolveDevice(_selectedDeviceId);
        if (device == null)
        {
            ReleaseOutputAndStreamLocked();
            StatusMessageRaised?.Invoke(this, "未检测到可用的音频输出设备。");
            return;
        }

        try
        {
            (WasapiOut output, bool exclusiveActive, int actualRate, int actualBits) =
                CreateAndInitWasapiOut(device, volume, decoded.SourceSampleRate);

            _wasapiOut = output;
            _wasapiOut.PlaybackStopped += OnWasapiPlaybackStopped;
            _isExclusiveActuallyActive = exclusiveActive;
            _isLoadedCached = true;

            long hwBytesPerSec = output.OutputWaveFormat?.AverageBytesPerSecond ?? 0;
            Interlocked.Exchange(ref _hwAvgBytesPerSec, hwBytesPerSec);
            Interlocked.Exchange(ref _clockAnchorMediaTicks, clampedStart.Ticks);
            Interlocked.Exchange(ref _clockAnchorHwSecBits, BitConverter.DoubleToInt64Bits(0.0));
            _hwClockBroken = hwBytesPerSec <= 0;

            PublishStatusLocked(decoded, device.FriendlyName, actualRate, actualBits);

            if (autoPlay)
            {
                _wasapiOut.Play();
                _isPlayingCached = true;
                PlaybackStateChanged?.Invoke(this, true);
            }
            else
            {
                _isPlayingCached = false;
                PlaybackStateChanged?.Invoke(this, false);
            }
        }
        catch (Exception ex)
        {
            ReleaseOutputAndStreamLocked();
            StatusMessageRaised?.Invoke(this, $"音频输出初始化失败：{ex.Message}");
            _isPlayingCached = false;
            PlaybackStateChanged?.Invoke(this, false);
        }
        finally
        {
            device.Dispose();
        }
    }

    private (WasapiOut Output, bool ExclusiveActive, int ActualRate, int ActualBits) CreateAndInitWasapiOut(
        MMDevice device,
        ISampleProvider floatChain,
        int preferredRate)
    {
        if (_useExclusiveMode)
        {
            var exclusiveAttempt = TryInitExclusive(device, floatChain, preferredRate);
            if (exclusiveAttempt != null)
            {
                return exclusiveAttempt.Value;
            }

            // Friendly automatic fallback to WASAPI Shared mode.
            _useExclusiveMode = false;
            StatusMessageRaised?.Invoke(
                this,
                "WASAPI 独占模式初始化失败（设备可能正被其他应用占用或不支持该格式），已自动回退到 WASAPI 共享模式。");
        }

        // Shared mode: timer-driven scheduling (useEventSync: false) avoids missed OS event wakeups across Pause/Seek/Stop transitions.
        var sharedOut = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: false, latency: 60);
        try
        {
            sharedOut.Init(floatChain);
            int mixRate = device.AudioClient.MixFormat.SampleRate;
            int mixBits = device.AudioClient.MixFormat.BitsPerSample;
            return (sharedOut, false, mixRate, mixBits);
        }
        catch
        {
            sharedOut.Dispose();
            throw;
        }
    }

    private static (WasapiOut Output, bool ExclusiveActive, int ActualRate, int ActualBits)? TryInitExclusive(
        MMDevice device,
        ISampleProvider floatChain,
        int preferredRate)
    {
        int sourceRate = floatChain.WaveFormat.SampleRate;
        int channels = floatChain.WaveFormat.Channels;
        int mixRate = device.AudioClient.MixFormat.SampleRate;

        // Build candidate sample rates: prefer source rate first, then device mix rate.
        var candidateRates = new List<int> { sourceRate };
        if (preferredRate > 0 && !candidateRates.Contains(preferredRate))
            candidateRates.Add(preferredRate);
        if (mixRate > 0 && !candidateRates.Contains(mixRate))
            candidateRates.Add(mixRate);

        foreach (int targetRate in candidateRates)
        {
            ISampleProvider rateMatched = targetRate == sourceRate
                ? floatChain
                : new WdlResamplingSampleProvider(floatChain, targetRate);

            // Try 24-bit PCM -> 16-bit PCM -> 32-bit IEEE Float in order of DAC compatibility & fidelity.
            var adapters = new Func<(IWaveProvider Provider, int Bits)>[]
            {
                () => (new SampleToWaveProvider24(rateMatched), 24),
                () => (new SampleToWaveProvider16(rateMatched), 16),
                () => (new SampleToWaveProvider(rateMatched), 32)
            };

            foreach (var buildAdapter in adapters)
            {
                (IWaveProvider provider, int bits) = buildAdapter();
                WasapiOut? exclusiveOut = null;
                try
                {
                    if (!device.AudioClient.IsFormatSupported(AudioClientShareMode.Exclusive, provider.WaveFormat))
                    {
                        continue;
                    }

                    exclusiveOut = new WasapiOut(device, AudioClientShareMode.Exclusive, useEventSync: true, latency: 50);
                    exclusiveOut.Init(provider);
                    return (exclusiveOut, true, targetRate, bits);
                }
                catch
                {
                    exclusiveOut?.Dispose();
                }
            }

            // Some drivers require explicit init attempt at MixFormat 16-bit/24-bit even when IsFormatSupported is strict.
            foreach (var buildAdapter in adapters)
            {
                (IWaveProvider provider, int bits) = buildAdapter();
                WasapiOut? exclusiveOut = null;
                try
                {
                    exclusiveOut = new WasapiOut(device, AudioClientShareMode.Exclusive, useEventSync: true, latency: 50);
                    exclusiveOut.Init(provider);
                    return (exclusiveOut, true, targetRate, bits);
                }
                catch
                {
                    exclusiveOut?.Dispose();
                }
            }
        }

        return null;
    }

    private void OnWasapiPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        if (_suppressPlaybackStopped || _disposed)
            return;

        bool reachedEnd = false;
        if (Monitor.TryEnter(_syncLock, 50))
        {
            try
            {
                if (_suppressPlaybackStopped || _disposed)
                    return;

                if (_decodedStream != null)
                {
                    try
                    {
                        var reader = _decodedStream.Reader;
                        reachedEnd = reader.Position >= reader.Length - reader.WaveFormat.AverageBytesPerSecond / 4
                                     || reader.CurrentTime >= reader.TotalTime - TimeSpan.FromMilliseconds(350);
                    }
                    catch
                    {
                        reachedEnd = false;
                    }
                }
            }
            finally
            {
                Monitor.Exit(_syncLock);
            }
        }

        _isPlayingCached = false;
        PlaybackStateChanged?.Invoke(this, false);

        if (e.Exception != null)
        {
            StatusMessageRaised?.Invoke(this, $"播放中断：{e.Exception.Message}");
            return;
        }

        if (reachedEnd)
        {
            TrackEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PublishStatusLocked(
        DecodedAudioStream? decoded,
        string? deviceName,
        int? actualRate = null,
        int? actualBits = null)
    {
        var status = decoded == null
            ? new AudioPipelineStatus
            {
                Format = "-",
                SampleRate = 0,
                BitsPerSample = 0,
                IsExclusive = _isExclusiveActuallyActive,
                DeviceName = deviceName ?? string.Empty
            }
            : new AudioPipelineStatus
            {
                Format = decoded.FormatTag,
                SampleRate = decoded.SourceSampleRate > 0 ? decoded.SourceSampleRate : (actualRate ?? 44100),
                BitsPerSample = decoded.SourceBitsPerSample > 0 ? decoded.SourceBitsPerSample : (actualBits ?? 16),
                IsExclusive = _isExclusiveActuallyActive,
                IsPlaying = _wasapiOut?.PlaybackState == PlaybackState.Playing,
                DeviceName = deviceName ?? string.Empty
            };

        PipelineStatusChanged?.Invoke(this, status);
    }

    private void ReleaseOutputAndStreamLocked()
    {
        _suppressPlaybackStopped = true;
        _isPlayingCached = false;
        _isLoadedCached = false;
        try
        {
            if (_wasapiOut != null)
            {
                _wasapiOut.PlaybackStopped -= OnWasapiPlaybackStopped;
                try { _wasapiOut.Stop(); } catch { }
                try { _wasapiOut.Dispose(); } catch { }
                _wasapiOut = null;
            }

            if (_decodedStream != null)
            {
                try { _decodedStream.Dispose(); } catch { }
                _decodedStream = null;
            }

            _decoderProvider = null;
            _equalizer = null;
            _softLimiter = null;
            _volumeProvider = null;
            _cachedTotalTime = TimeSpan.Zero;
            Interlocked.Exchange(ref _hwAvgBytesPerSec, 0);
            Interlocked.Exchange(ref _clockAnchorMediaTicks, 0);
            Interlocked.Exchange(ref _clockAnchorHwSecBits, 0);
            _hwClockBroken = false;
        }
        finally
        {
            _suppressPlaybackStopped = false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        RunOnMta(() =>
        {
            lock (_syncLock)
            {
                ReleaseOutputAndStreamLocked();
            }
        });
    }
}