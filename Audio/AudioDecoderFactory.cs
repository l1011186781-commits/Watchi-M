using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace WatchiM.Audio;

/// <summary>
/// Holds an opened audio stream and its 32-bit float ISampleProvider entry point.
/// </summary>
public sealed class DecodedAudioStream : IDisposable
{
    public required WaveStream Reader { get; init; }
    public required ISampleProvider SampleProvider { get; init; }
    public required string FormatTag { get; init; }
    public required int SourceSampleRate { get; init; }
    public required int SourceBitsPerSample { get; init; }

    public void Dispose()
    {
        Reader.Dispose();
    }
}

/// <summary>
/// Decodes local audio files (MP3, FLAC, WAV, OGG, etc.) into a unified 32-bit float ISampleProvider.
/// </summary>
public static class AudioDecoderFactory
{
    public static readonly string[] SupportedExtensions =
    [
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".wma"
    ];

    public static bool IsSupportedAudioFile(string path)
    {
        string ext = Path.GetExtension(path);
        return SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
    }

    public static DecodedAudioStream Open(string filePath, int knownSampleRate = 0, int knownBitsPerSample = 0)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        WaveStream reader;
        ISampleProvider sampleProvider;
        string formatTag;
        int sourceBits;

        switch (ext)
        {
            case ".ogg":
                var vorbis = new VorbisWaveReader(filePath);
                reader = vorbis;
                sampleProvider = vorbis;
                formatTag = "OGG";
                sourceBits = 32;
                break;

            case ".mp3":
                var mp3 = new Mp3FileReader(filePath);
                reader = mp3;
                sampleProvider = mp3.ToSampleProvider();
                formatTag = "MP3";
                sourceBits = 16;
                break;

            case ".wav":
                var wav = new WaveFileReader(filePath);
                reader = wav;
                sampleProvider = wav.ToSampleProvider();
                formatTag = "WAV";
                sourceBits = wav.WaveFormat.BitsPerSample;
                break;

            default:
                var mf = new MediaFoundationReader(filePath);
                reader = mf;
                sampleProvider = mf.ToSampleProvider();
                formatTag = ext.TrimStart('.').ToUpperInvariant();
                sourceBits = mf.WaveFormat.BitsPerSample;
                break;
        }

        // Normalize mono tracks to stereo so stereo WASAPI endpoints and EQ work consistently.
        if (sampleProvider.WaveFormat.Channels == 1)
        {
            sampleProvider = new MonoToStereoSampleProvider(sampleProvider);
        }

        // Use pre-parsed TrackItem telemetry when present to avoid re-opening the file with TagLib on play.
        int sourceRate = knownSampleRate > 0 ? knownSampleRate : sampleProvider.WaveFormat.SampleRate;
        if (knownBitsPerSample > 0)
        {
            sourceBits = knownBitsPerSample;
        }
        else if (knownSampleRate <= 0)
        {
            try
            {
                using var tagFile = TagLib.File.Create(filePath);
                if (tagFile.Properties.AudioSampleRate > 0)
                {
                    sourceRate = tagFile.Properties.AudioSampleRate;
                }
                if (tagFile.Properties.BitsPerSample > 0)
                {
                    sourceBits = tagFile.Properties.BitsPerSample;
                }
            }
            catch
            {
                // Keep decoded stream telemetry if TagLib inspection fails.
            }
        }

        return new DecodedAudioStream
        {
            Reader = reader,
            SampleProvider = sampleProvider,
            FormatTag = formatTag,
            SourceSampleRate = sourceRate,
            SourceBitsPerSample = sourceBits
        };
    }
}