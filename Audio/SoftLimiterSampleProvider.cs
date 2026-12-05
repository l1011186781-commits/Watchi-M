using NAudio.Wave;

namespace WatchiM.Audio;

/// <summary>
/// Soft-knee anti-clipping limiter placed after the equalizer in the 32-bit float DSP chain.
/// </summary>
public sealed class SoftLimiterSampleProvider : ISampleProvider
{
    private const float Threshold = 0.88f;
    private const float Headroom = 1.0f - Threshold;
    private const float CeilingScale = 0.995f;

    private readonly ISampleProvider _source;
    private volatile bool _isEnabled;

    public WaveFormat WaveFormat => _source.WaveFormat;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public SoftLimiterSampleProvider(ISampleProvider source, bool isEnabled = true)
    {
        _source = source;
        _isEnabled = isEnabled;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int samplesRead = _source.Read(buffer, offset, count);
        if (!_isEnabled || samplesRead == 0)
            return samplesRead;

        for (int i = 0; i < samplesRead; i++)
        {
            float x = buffer[offset + i];
            float abs = MathF.Abs(x);
            if (abs > Threshold)
            {
                float over = (abs - Threshold) / Headroom;
                float limited = Threshold + (CeilingScale - Threshold) * MathF.Tanh(over);
                buffer[offset + i] = x >= 0f ? limited : -limited;
            }
        }

        return samplesRead;
    }
}