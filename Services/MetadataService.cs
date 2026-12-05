using System.Buffers;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TagLib.Id3v2;
using WatchiM.Models;

namespace WatchiM.Services;

/// <summary>
/// Reads audio metadata, album artwork thumbnails, and embedded lyrics (USLT, SYLT, Xiph, Apple tags).
/// Single-pass TagLib reading + ArrayPool pixel buffers + frozen Bitmaps for zero-GC cross-thread safety.
/// </summary>
public sealed class MetadataService
{
    public const int LibraryCoverPixelWidth = 320;
    private static readonly object CacheWriteGate = new();

    public TrackItem ReadTrackMetadata(string filePath)
    {
        var item = new TrackItem
        {
            FilePath = filePath,
            FormatTag = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant()
        };

        try
        {
            using var file = TagLib.File.Create(filePath);
            ExtractMetadata(file, item);
        }
        catch
        {
            // Keep filename-based fallback metadata if tags are missing or malformed.
        }

        return item;
    }

    public LibrarySong ReadLibrarySong(string filePath, string coverCacheDir)
    {
        var meta = new TrackItem
        {
            FilePath = filePath,
            FormatTag = Path.GetExtension(filePath).TrimStart('.').ToUpperInvariant()
        };
        string? cachePath = null;

        // Single-pass TagLib open: read both tags and album cover thumbnail without opening file twice.
        try
        {
            using var file = TagLib.File.Create(filePath);
            ExtractMetadata(file, meta);

            var pic = file.Tag.Pictures.FirstOrDefault();
            if (pic?.Data?.Data is { Length: > 0 } picBytes)
            {
                cachePath = SaveThumbnailBytesToCache(picBytes, coverCacheDir);
            }
        }
        catch
        {
            // Keep filename fallback if tags fail.
        }

        long sizeBytes = 0;
        try
        {
            sizeBytes = new FileInfo(filePath).Length;
        }
        catch
        {
            // Ignore transient file stat error.
        }

        return new LibrarySong
        {
            FilePath = filePath,
            Title = meta.Title,
            Artist = meta.Artist,
            Album = meta.Album,
            DurationSeconds = meta.Duration.TotalSeconds,
            FileSizeBytes = sizeBytes,
            AddedAtUtc = DateTime.UtcNow,
            FormatTag = meta.FormatTag,
            CoverCachePath = cachePath,
            CoverThumbnail = LoadThumbnail(cachePath)
        };
    }

    private static void ExtractMetadata(TagLib.File file, TrackItem item)
    {
        item.Title = file.Tag.Title?.Trim() ?? string.Empty;
        item.Artist = file.Tag.FirstPerformer?.Trim()
                      ?? string.Join(" / ", file.Tag.Performers.Where(p => !string.IsNullOrWhiteSpace(p)));
        item.Album = file.Tag.Album?.Trim() ?? string.Empty;
        item.Duration = file.Properties.Duration;
        item.SampleRate = file.Properties.AudioSampleRate;
        item.BitsPerSample = file.Properties.BitsPerSample;
    }

    private static string? SaveThumbnailBytesToCache(byte[] picBytes, string coverCacheDir)
    {
        try
        {
            byte[] hash = SHA256.HashData(picBytes);
            string hashName = Convert.ToHexString(hash)[..16].ToLowerInvariant();
            string cachePath = Path.Combine(coverCacheDir, $"{hashName}_hd.png");

            if (File.Exists(cachePath))
                return cachePath;

            BitmapSource? thumb = DecodeImageBytes(picBytes, LibraryCoverPixelWidth);
            if (thumb == null)
                return null;

            lock (CacheWriteGate)
            {
                if (!File.Exists(cachePath))
                {
                    Directory.CreateDirectory(coverCacheDir);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(thumb));
                    using var fs = File.Create(cachePath);
                    encoder.Save(fs);
                }
            }

            return cachePath;
        }
        catch
        {
            return null;
        }
    }

    public ImageSource? ReadAlbumCover(string filePath)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);
            var pic = file.Tag.Pictures.FirstOrDefault();
            if (pic?.Data?.Data == null || pic.Data.Data.Length == 0)
                return null;

            return DecodeImageBytes(pic.Data.Data, 360);
        }
        catch
        {
            return null;
        }
    }

    public string? SaveThumbnailToCache(string filePath, string coverCacheDir)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);
            var pic = file.Tag.Pictures.FirstOrDefault();
            if (pic?.Data?.Data == null || pic.Data.Data.Length == 0)
                return null;

            Directory.CreateDirectory(coverCacheDir);
            byte[] hash = SHA256.HashData(pic.Data.Data);
            string hashName = Convert.ToHexString(hash)[..16].ToLowerInvariant();
            string cachePath = Path.Combine(coverCacheDir, $"{hashName}_hd.png");

            if (!File.Exists(cachePath))
            {
                BitmapSource? thumb = DecodeImageBytes(pic.Data.Data, LibraryCoverPixelWidth);
                if (thumb == null)
                    return null;

                lock (CacheWriteGate)
                {
                    if (!File.Exists(cachePath))
                    {
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(thumb));
                        using var fs = File.Create(cachePath);
                        encoder.Save(fs);
                    }
                }
            }

            return cachePath;
        }
        catch
        {
            return null;
        }
    }

    public static ImageSource? LoadThumbnail(string? cachePath)
    {
        if (string.IsNullOrWhiteSpace(cachePath) || !File.Exists(cachePath))
            return null;

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = LibraryCoverPixelWidth;
            bitmap.UriSource = new Uri(cachePath!, UriKind.Absolute);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public string? ReadEmbeddedLyrics(string filePath)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);

            // 1. Standard TagLib Lyrics (ID3v2 USLT, Vorbis LYRICS, etc.)
            if (!string.IsNullOrWhiteSpace(file.Tag.Lyrics))
                return file.Tag.Lyrics;

            // 2. ID3v2 SYLT (Synchronized Lyrics Frame)
            if (file.GetTag(TagLib.TagTypes.Id3v2) is TagLib.Id3v2.Tag id3v2)
            {
                var sylt = id3v2.GetFrames<SynchronisedLyricsFrame>().FirstOrDefault();
                if (sylt?.Text != null && sylt.Text.Length > 0)
                {
                    var sb = new StringBuilder();
                    foreach (SynchedText line in sylt.Text.OrderBy(t => t.Time))
                    {
                        if (string.IsNullOrWhiteSpace(line.Text))
                            continue;
                        var ts = TimeSpan.FromMilliseconds(Math.Max(0, line.Time));
                        sb.Append('[');
                        sb.Append(((int)ts.TotalMinutes).ToString("00"));
                        sb.Append(':');
                        sb.Append(ts.Seconds.ToString("00"));
                        sb.Append('.');
                        sb.Append(ts.Milliseconds.ToString("000"));
                        sb.Append(']');
                        sb.AppendLine(line.Text.Trim());
                    }

                    if (sb.Length > 0)
                        return sb.ToString();
                }
            }

            // 3. Vorbis / FLAC XiphComment custom lyric fields
            if (file.GetTag(TagLib.TagTypes.Xiph) is TagLib.Ogg.XiphComment xiph)
            {
                foreach (string key in new[] { "LYRICS", "SYNCEDLYRICS", "UNSYNCEDLYRICS", "UNSYNCED LYRICS" })
                {
                    string[] vals = xiph.GetField(key);
                    string joined = string.Join("\n", vals.Where(v => !string.IsNullOrWhiteSpace(v)));
                    if (!string.IsNullOrWhiteSpace(joined))
                        return joined;
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeImageBytes(byte[] bytes, int decodeWidth)
    {
        using var ms = new MemoryStream(bytes);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.DecodePixelWidth = decodeWidth;
        bitmap.StreamSource = ms;
        bitmap.EndInit();

        BitmapSource result = TrimDarkBorders(bitmap);
        result.Freeze();
        return result;
    }

    private static BitmapSource TrimDarkBorders(BitmapSource source)
    {
        int w = source.PixelWidth;
        int h = source.PixelHeight;
        if (w < 32 || h < 32)
            return source;

        var bgra = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        int stride = w * 4;
        int neededBytes = stride * h;
        byte[] pixels = ArrayPool<byte>.Shared.Rent(neededBytes);
        try
        {
            bgra.CopyPixels(pixels, stride, 0);

            bool IsDarkRow(int y)
            {
                int rowOffset = y * stride;
                int step = Math.Max(1, w / 32);
                int samples = 0;
                int darkSamples = 0;
                for (int x = 0; x < w; x += step)
                {
                    int idx = rowOffset + x * 4;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    samples++;
                    if (r < 26 && g < 26 && b < 26)
                        darkSamples++;
                }
                return samples > 0 && darkSamples >= samples * 0.92;
            }

            bool IsDarkCol(int x, int topBound, int bottomBound)
            {
                int step = Math.Max(1, (bottomBound - topBound) / 32);
                int samples = 0;
                int darkSamples = 0;
                for (int y = topBound; y <= bottomBound; y += step)
                {
                    int idx = y * stride + x * 4;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    samples++;
                    if (r < 26 && g < 26 && b < 26)
                        darkSamples++;
                }
                return samples > 0 && darkSamples >= samples * 0.92;
            }

            int maxTrimY = (int)(h * 0.22);
            int maxTrimX = (int)(w * 0.22);

            int top = 0;
            while (top < maxTrimY && IsDarkRow(top)) top++;

            int bottom = h - 1;
            while (bottom > h - 1 - maxTrimY && bottom > top + 16 && IsDarkRow(bottom)) bottom--;

            int left = 0;
            while (left < maxTrimX && IsDarkCol(left, top, bottom)) left++;

            int right = w - 1;
            while (right > w - 1 - maxTrimX && right > left + 16 && IsDarkCol(right, top, bottom)) right--;

            int cropW = right - left + 1;
            int cropH = bottom - top + 1;

            if (cropW < w || cropH < h)
            {
                return new CroppedBitmap(bgra, new System.Windows.Int32Rect(left, top, cropW, cropH));
            }

            return source;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }
}