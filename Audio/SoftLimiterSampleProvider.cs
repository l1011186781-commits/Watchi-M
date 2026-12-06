using NAudio.Wave;

namespace WatchiM.Audio;

/// <summary>
/// Stereo-linked envelope-following peak limiter placed after the equalizer in the 32-bit float DSP chain.
/// Uses fast attack and smooth release gain reduction instead of waveshaping clipping to prevent harsh distortion.
/// </summary>
public sealed class SoftLimiterSampleProvider : ISampleProvider
{
    private const float Threshold = 0.94f;
    private const float HardCeiling = 0.995f;

    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float _attackCoeff;
    private readonly float _releaseCoeff;
    private volatile bool _isEnabled;
    private float _envelopeGain = 1.0f;

    public WaveFormat WaveFormat => _source.WaveFormat;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => _isEnabled = value;
    }

    public SoftLimiterSampleProvider(ISampleProvider source, bool isEnabled = true)
    {
        _source = source;
        _channels = Math.Max(1, source.WaveFormat.Channels);
        int sampleRate = Math.Max(8000, source.WaveFormat.SampleRate);
        _attackCoeff = MathF.Exp(-1.0f / (0.0005f * sampleRate));  // 0.5 ms fast peak catch
        _releaseCoeff = MathF.Exp(-1.0f / (0.100f * sampleRate));  // 100 ms smooth recovery
        _isEnabled = isEnabled;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int samplesRead = _source.Read(buffer, offset, count);
        if (samplesRead == 0)
            return 0;

        if (!_isEnabled)
        {
            _envelopeGain = 1.0f;
            return samplesRead;
        }

        int frames = samplesRead / _channels;
        for (int f = 0; f < frames; f++)
        {
            int framePos = offset + f * _channels;
            float framePeak = 0f;
            for (int c = 0; c < _channels; c++)
            {
                float abs = MathF.Abs(buffer[framePos + c]);
                if (abs > framePeak)
                {
                    framePeak = abs;
                }
            }

            float targetGain = framePeak > Threshold ? Threshold / framePeak : 1.0f;
            float coeff = targetGain < _envelopeGain ? _attackCoeff : _releaseCoeff;
            _envelopeGain = coeff * _envelopeGain + (1.0f - coeff) * targetGain;

            for (int c = 0; c < _channels; c++)
            {
                float limited = buffer[framePos + c] * _envelopeGain;
                buffer[framePos + c] = Math.Clamp(limited, -HardCeiling, HardCeiling);
            }
        }

        return samplesRead;
    }
}
