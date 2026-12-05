using NAudio.Dsp;
using NAudio.Wave;

namespace WatchiM.Audio;

/// <summary>
/// Thread-safe 10-band cascaded BiQuad PeakingEQ ISampleProvider.
/// </summary>
public sealed class EqualizerSampleProvider : ISampleProvider
{
    public static readonly float[] BandFrequencies =
    [
        31f, 62f, 125f, 250f, 500f, 1000f, 2000f, 4000f, 8000f, 16000f
    ];

    public static readonly string[] BandLabels =
    [
        "31Hz", "62Hz", "125Hz", "250Hz", "500Hz", "1kHz", "2kHz", "4kHz", "8kHz", "16kHz"
    ];

    private const float BandQ = 1.414f;

    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly int _sampleRate;
    private readonly BiQuadFilter[,] _filters;
    private readonly float[] _gains = new float[10];
    private readonly int[] _dirtyFlags = new int[10];
    private volatile bool _isEnabled = true;

    public WaveFormat WaveFormat => _source.WaveFormat;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public EqualizerSampleProvider(ISampleProvider source, IReadOnlyList<double>? initialGains = null, bool isEnabled = true)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _sampleRate = source.WaveFormat.SampleRate;
        _isEnabled = isEnabled;
        _filters = new BiQuadFilter[_channels, 10];

        for (int b = 0; b < 10; b++)
        {
            float gain = initialGains != null && b < initialGains.Count
                ? ClampGain((float)initialGains[b])
                : 0f;
            _gains[b] = gain;

            float freq = Math.Min(BandFrequencies[b], _sampleRate * 0.45f);
            for (int c = 0; c < _channels; c++)
            {
                _filters[c, b] = BiQuadFilter.PeakingEQ(_sampleRate, freq, BandQ, gain);
            }
        }
    }

    public void UpdateBandGain(int bandIndex, double gainDb)
    {
        if (bandIndex < 0 || bandIndex >= 10)
            return;

        Volatile.Write(ref _gains[bandIndex], ClampGain((float)gainDb));
        Volatile.Write(ref _dirtyFlags[bandIndex], 1);
    }

    public void UpdateAllBands(IReadOnlyList<double> gains)
    {
        int count = Math.Min(10, gains.Count);
        for (int i = 0; i < count; i++)
        {
            UpdateBandGain(i, gains[i]);
        }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int samplesRead = _source.Read(buffer, offset, count);
        if (samplesRead == 0)
            return 0;

        // Refresh dirty filter coefficients on the audio thread with zero locks or allocations.
        for (int b = 0; b < 10; b++)
        {
            if (Interlocked.Exchange(ref _dirtyFlags[b], 0) == 1)
            {
                float gain = Volatile.Read(ref _gains[b]);
                float freq = Math.Min(BandFrequencies[b], _sampleRate * 0.45f);
                for (int c = 0; c < _channels; c++)
                {
                    _filters[c, b].SetPeakingEq(_sampleRate, freq, BandQ, gain);
                }
            }
        }

        if (!_isEnabled)
            return samplesRead;

        // Check which bands actually have non-zero gain to allow clean pass-through when flat.
        bool anyActive = false;
        for (int b = 0; b < 10; b++)
        {
            if (Math.Abs(Volatile.Read(ref _gains[b])) >= 0.01f)
            {
                anyActive = true;
                break;
            }
        }

        if (!anyActive)
            return samplesRead;

        for (int n = 0; n < samplesRead; n++)
        {
            int channel = n % _channels;
            float sample = buffer[offset + n];
            for (int b = 0; b < 10; b++)
            {
                if (Math.Abs(_gains[b]) >= 0.01f)
                {
                    sample = _filters[channel, b].Transform(sample);
                }
            }
            buffer[offset + n] = sample;
        }

        return samplesRead;
    }

    private static float ClampGain(float db) => Math.Clamp(db, -12f, 12f);
}