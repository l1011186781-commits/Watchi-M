using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using WatchiM.Models;

namespace WatchiM.Services;

/// <summary>
/// Loads and parses timed .lrc files and embedded lyrics with automatic UTF-8 / GB18030 detection,
/// fuzzy matching, stable chronological ordering, bilingual line merging, and plain-text fallback.
/// </summary>
public sealed partial class LrcParserService
{
    private readonly MetadataService _metadataService;

    [GeneratedRegex(@"\[\s*(\d{1,3})\s*:\s*(\d{1,2})(?:\s*[.,:]\s*(\d{1,4}))?(?:\s*-\s*\d+)?\s*\]", RegexOptions.Compiled)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(@"<\s*\d{1,3}\s*:\s*\d{1,2}(?:\s*[.,:]\s*(\d{1,4}))?(?:\s*-\s*\d+)?\s*>", RegexOptions.Compiled)]
    private static partial Regex InlineKaraokeTagRegex();

    [GeneratedRegex(@"^\[\s*offset\s*:\s*([+-]?\d+)\s*\]$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex OffsetTagRegex();

    [GeneratedRegex(@"^\[\s*[a-zA-Z]{1,10}\s*:[^\]]*\]$", RegexOptions.Compiled)]
    private static partial Regex MetadataTagLineRegex();

    [GeneratedRegex(@"^\d{1,3}[\s._-]+", RegexOptions.Compiled)]
    private static partial Regex LeadingTrackNumberRegex();

    public LrcParserService(MetadataService metadataService)
    {
        _metadataService = metadataService;
    }

    public IReadOnlyList<LyricLine> LoadLyricsForTrack(
        string audioFilePath,
        string? title = null,
        string? artist = null,
        TimeSpan? trackDuration = null)
    {
        string? lrcContent = null;
        string? matchedLrcPath = FindMatchingLrcFile(audioFilePath, title, artist);
        if (matchedLrcPath != null)
        {
            lrcContent = ReadTextAutoEncoding(matchedLrcPath);
        }

        if (string.IsNullOrWhiteSpace(lrcContent))
        {
            lrcContent = _metadataService.ReadEmbeddedLyrics(audioFilePath);
        }

        return string.IsNullOrWhiteSpace(lrcContent)
            ? Array.Empty<LyricLine>()
            : Parse(lrcContent, trackDuration);
    }

    public static IReadOnlyList<LyricLine> LoadFromLrcFile(string lrcPath, TimeSpan? trackDuration = null)
    {
        if (!File.Exists(lrcPath))
            return Array.Empty<LyricLine>();

        string content = ReadTextAutoEncoding(lrcPath);
        return string.IsNullOrWhiteSpace(content)
            ? Array.Empty<LyricLine>()
            : Parse(content, trackDuration);
    }

    public static IReadOnlyList<LyricLine> Parse(string rawContent, TimeSpan? trackDuration = null)
    {
        var results = new List<LyricLine>();
        int globalOffsetMs = 0;

        string[] lines = rawContent.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();
            if (string.IsNullOrEmpty(line))
                continue;

            var offsetMatch = OffsetTagRegex().Match(line);
            if (offsetMatch.Success && int.TryParse(offsetMatch.Groups[1].Value, out int parsedOffset))
            {
                globalOffsetMs = parsedOffset;
                continue;
            }

            var matches = TimestampRegex().Matches(line);
            if (matches.Count == 0)
                continue;

            // Remove line timestamps and enhanced-LRC inline word timestamps <mm:ss.xx>.
            string text = TimestampRegex().Replace(line, string.Empty);
            text = InlineKaraokeTagRegex().Replace(text, string.Empty).Trim();
            if (string.IsNullOrEmpty(text))
                continue;

            foreach (Match m in matches)
            {
                if (!int.TryParse(m.Groups[1].Value, out int minutes) ||
                    !int.TryParse(m.Groups[2].Value, out int seconds))
                {
                    continue;
                }

                int milliseconds = 0;
                if (m.Groups[3].Success)
                {
                    string frac = m.Groups[3].Value;
                    milliseconds = frac.Length switch
                    {
                        1 => int.Parse(frac) * 100,
                        2 => int.Parse(frac) * 10,
                        3 => int.Parse(frac),
                        _ => int.Parse(frac[..3])
                    };
                }

                long totalMs = (minutes * 60L + seconds) * 1000L + milliseconds - globalOffsetMs;
                if (totalMs < 0)
                    totalMs = 0;

                results.Add(new LyricLine
                {
                    Time = TimeSpan.FromMilliseconds(totalMs),
                    Text = text
                });
            }
        }

        if (results.Count > 0)
        {
            // LINQ OrderBy is guaranteed stable so bilingual lines with identical timestamps stay in order.
            var ordered = results.OrderBy(l => l.Time).ToList();
            return MergeSameTimestampLines(ordered);
        }

        // Plain unsynced lyrics fallback: distribute non-empty lines sequentially across track duration.
        return ParseUnsyncedFallback(lines, trackDuration);
    }

    private static IReadOnlyList<LyricLine> MergeSameTimestampLines(List<LyricLine> ordered)
    {
        var merged = new List<LyricLine>(ordered.Count);
        foreach (LyricLine item in ordered)
        {
            if (merged.Count > 0 && Math.Abs((item.Time - merged[^1].Time).TotalMilliseconds) <= 20)
            {
                string combined = string.Equals(merged[^1].Text, item.Text, StringComparison.Ordinal)
                    ? merged[^1].Text
                    : $"{merged[^1].Text}\n{item.Text}";
                merged[^1] = new LyricLine { Time = merged[^1].Time, Text = combined };
            }
            else
            {
                merged.Add(item);
            }
        }

        return merged;
    }

    private static IReadOnlyList<LyricLine> ParseUnsyncedFallback(string[] lines, TimeSpan? trackDuration)
    {
        var plainLines = new List<string>();
        foreach (string raw in lines)
        {
            string trimmed = raw.Trim();
            if (string.IsNullOrEmpty(trimmed) || MetadataTagLineRegex().IsMatch(trimmed))
                continue;
            plainLines.Add(trimmed);
        }

        if (plainLines.Count == 0)
            return Array.Empty<LyricLine>();

        double totalSec = trackDuration.HasValue && trackDuration.Value.TotalSeconds > 10
            ? trackDuration.Value.TotalSeconds
            : plainLines.Count * 4.0;

        double startSec = Math.Min(2.0, totalSec * 0.05);
        double usableSec = Math.Max(plainLines.Count * 1.5, totalSec * 0.88 - startSec);
        double step = plainLines.Count > 1 ? usableSec / plainLines.Count : 0;

        var timed = new List<LyricLine>(plainLines.Count);
        for (int i = 0; i < plainLines.Count; i++)
        {
            timed.Add(new LyricLine
            {
                Time = TimeSpan.FromSeconds(startSec + i * step),
                Text = plainLines[i]
            });
        }

        return timed;
    }

    public static int FindActiveLineIndex(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0)
            return -1;

        int low = 0;
        int high = lines.Count - 1;
        int match = -1;

        while (low <= high)
        {
            int mid = low + (high - low) / 2;
            if (lines[mid].Time <= position)
            {
                match = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return match;
    }

    private static string? FindMatchingLrcFile(string audioFilePath, string? title, string? artist)
    {
        string exactSameDir = Path.ChangeExtension(audioFilePath, ".lrc");
        if (File.Exists(exactSameDir))
            return exactSameDir;

        string? dir = Path.GetDirectoryName(audioFilePath);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return null;

        string stem = Path.GetFileNameWithoutExtension(audioFilePath);
        string cleanStem = LeadingTrackNumberRegex().Replace(stem, string.Empty).Trim();

        var candidateDirs = new List<string> { dir };
        foreach (string sub in new[] { "Lyrics", "lyrics", "LRC", "lrc", "歌词" })
        {
            string subPath = Path.Combine(dir, sub);
            if (Directory.Exists(subPath))
                candidateDirs.Add(subPath);
        }

        string? parentDir = Directory.GetParent(dir)?.FullName;
        if (!string.IsNullOrEmpty(parentDir))
        {
            foreach (string sub in new[] { "Lyrics", "LRC", "歌词" })
            {
                string pSub = Path.Combine(parentDir, sub);
                if (Directory.Exists(pSub))
                    candidateDirs.Add(pSub);
            }
        }

        var preferredNames = new List<string> { stem, cleanStem };
        if (!string.IsNullOrWhiteSpace(title))
        {
            preferredNames.Add(title.Trim());
            if (!string.IsNullOrWhiteSpace(artist))
            {
                preferredNames.Add($"{artist.Trim()} - {title.Trim()}");
                preferredNames.Add($"{title.Trim()} - {artist.Trim()}");
            }
        }

        foreach (string searchDir in candidateDirs)
        {
            foreach (string name in preferredNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(searchDir, name + ".lrc");
                if (File.Exists(candidate))
                    return candidate;
            }
        }

        // Case-insensitive partial stem fallback in same/lyrics folder when unique.
        try
        {
            foreach (string searchDir in candidateDirs)
            {
                var lrcFiles = Directory.EnumerateFiles(searchDir, "*.lrc", SearchOption.TopDirectoryOnly).ToList();
                var fuzzyMatch = lrcFiles.FirstOrDefault(f =>
                {
                    string fStem = Path.GetFileNameWithoutExtension(f);
                    return (!string.IsNullOrEmpty(cleanStem) && fStem.Contains(cleanStem, StringComparison.OrdinalIgnoreCase)) ||
                           (!string.IsNullOrWhiteSpace(title) && fStem.Contains(title.Trim(), StringComparison.OrdinalIgnoreCase));
                });
                if (fuzzyMatch != null)
                    return fuzzyMatch;
            }
        }
        catch
        {
            // Ignore directory enumeration permission errors.
        }

        return null;
    }

    private static string ReadTextAutoEncoding(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0)
            return string.Empty;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                return Encoding.GetEncoding("GB18030").GetString(bytes);
            }
            catch
            {
                return Encoding.GetEncoding(936).GetString(bytes);
            }
        }
    }
}