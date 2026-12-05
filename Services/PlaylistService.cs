using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Threading;
using WatchiM.Audio;
using WatchiM.Models;
using Application = System.Windows.Application;

namespace WatchiM.Services;

/// <summary>
/// Manages the playlist collection, parallel folder import via Channel&lt;TrackItem&gt;, deduplication, and playback rules.
/// </summary>
public sealed class PlaylistService
{
    private readonly MetadataService _metadataService;
    private readonly Random _random = new();
    private readonly Stack<int> _shuffleHistory = new();

    public ObservableCollection<TrackItem> Tracks { get; } = [];
    public int CurrentIndex { get; private set; } = -1;
    public TrackItem? CurrentTrack =>
        CurrentIndex >= 0 && CurrentIndex < Tracks.Count ? Tracks[CurrentIndex] : null;

    public PlaylistService(MetadataService metadataService)
    {
        _metadataService = metadataService;
    }

    public IReadOnlyList<TrackItem> ImportPaths(IEnumerable<string> paths)
    {
        List<string> filesToAdd = DiscoverNewAudioFiles(paths);
        var added = new List<TrackItem>(filesToAdd.Count);
        foreach (string file in filesToAdd)
        {
            TrackItem item = _metadataService.ReadTrackMetadata(file);
            Tracks.Add(item);
            added.Add(item);
        }

        return added;
    }

    public async Task<IReadOnlyList<TrackItem>> ImportPathsAsync(
        IEnumerable<string> paths,
        CancellationToken cancellationToken = default)
    {
        var pathSnapshot = paths.ToList();
        var existingSnapshot = new HashSet<string>(
            Tracks.Select(t => Path.GetFullPath(t.FilePath)),
            StringComparer.OrdinalIgnoreCase);

        List<string> filesToAdd = await Task.Run(() =>
        {
            var found = new List<string>();
            foreach (string rawPath in pathSnapshot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                if (File.Exists(rawPath) && AudioDecoderFactory.IsSupportedAudioFile(rawPath))
                {
                    string full = Path.GetFullPath(rawPath);
                    if (existingSnapshot.Add(full)) found.Add(full);
                }
                else if (Directory.Exists(rawPath))
                {
                    try
                    {
                        foreach (string file in Directory
                            .EnumerateFiles(rawPath, "*.*", SearchOption.AllDirectories)
                            .Where(AudioDecoderFactory.IsSupportedAudioFile)
                            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                        {
                            string full = Path.GetFullPath(file);
                            if (existingSnapshot.Add(full)) found.Add(full);
                        }
                    }
                    catch
                    {
                        // Skip inaccessible folders without failing the whole import.
                    }
                }
            }
            return found;
        }, cancellationToken).ConfigureAwait(false);

        if (filesToAdd.Count == 0)
            return Array.Empty<TrackItem>();

        var trackChannel = Channel.CreateUnbounded<TrackItem>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        Task producer = Task.Run(async () =>
        {
            try
            {
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CancellationToken = cancellationToken
                };

                await Parallel.ForEachAsync(filesToAdd, options, async (file, ct) =>
                {
                    TrackItem item = _metadataService.ReadTrackMetadata(file);
                    await trackChannel.Writer.WriteAsync(item, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            finally
            {
                trackChannel.Writer.TryComplete();
            }
        }, cancellationToken);

        var allAdded = new List<TrackItem>(filesToAdd.Count);
        var batch = new List<TrackItem>(64);
        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));

        while (!cancellationToken.IsCancellationRequested)
        {
            while (trackChannel.Reader.TryRead(out TrackItem? item))
            {
                batch.Add(item);
            }

            if (batch.Count > 0)
            {
                TrackItem[] snapshot = batch.ToArray();
                batch.Clear();
                allAdded.AddRange(snapshot);
                await dispatcher.InvokeAsync(() =>
                {
                    foreach (TrackItem item in snapshot)
                    {
                        Tracks.Add(item);
                    }
                }, DispatcherPriority.Background, cancellationToken);
            }

            if (trackChannel.Reader.Completion.IsCompleted)
                break;

            if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                break;
        }

        while (trackChannel.Reader.TryRead(out TrackItem? tail))
        {
            batch.Add(tail);
        }

        if (batch.Count > 0)
        {
            TrackItem[] snapshot = batch.ToArray();
            batch.Clear();
            allAdded.AddRange(snapshot);
            await dispatcher.InvokeAsync(() =>
            {
                foreach (TrackItem item in snapshot)
                {
                    Tracks.Add(item);
                }
            }, DispatcherPriority.Background, cancellationToken);
        }

        await producer.ConfigureAwait(false);
        return allAdded;
    }

    private List<string> DiscoverNewAudioFiles(IEnumerable<string> paths)
    {
        var filesToAdd = new List<string>();
        var existing = new HashSet<string>(
            Tracks.Select(t => Path.GetFullPath(t.FilePath)),
            StringComparer.OrdinalIgnoreCase);

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            if (File.Exists(rawPath) && AudioDecoderFactory.IsSupportedAudioFile(rawPath))
            {
                string full = Path.GetFullPath(rawPath);
                if (existing.Add(full)) filesToAdd.Add(full);
            }
            else if (Directory.Exists(rawPath))
            {
                try
                {
                    foreach (string file in Directory
                        .EnumerateFiles(rawPath, "*.*", SearchOption.AllDirectories)
                        .Where(AudioDecoderFactory.IsSupportedAudioFile)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        string full = Path.GetFullPath(file);
                        if (existing.Add(full)) filesToAdd.Add(full);
                    }
                }
                catch
                {
                    // Skip inaccessible folders without failing the whole import.
                }
            }
        }

        return filesToAdd;
    }

    public (TrackItem? Track, bool Added) EnqueueFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath) || !AudioDecoderFactory.IsSupportedAudioFile(filePath))
            return (null, false);

        string full = Path.GetFullPath(filePath);
        TrackItem? existing = Tracks.FirstOrDefault(
            t => string.Equals(Path.GetFullPath(t.FilePath), full, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
            return (existing, false);

        TrackItem item = _metadataService.ReadTrackMetadata(full);
        Tracks.Add(item);
        return (item, true);
    }

    public void SetCurrentTrack(TrackItem? track)
    {
        for (int i = 0; i < Tracks.Count; i++)
        {
            bool match = ReferenceEquals(Tracks[i], track);
            Tracks[i].IsPlaying = match;
            if (match)
            {
                if (CurrentIndex >= 0 && CurrentIndex != i)
                {
                    _shuffleHistory.Push(CurrentIndex);
                }
                CurrentIndex = i;
            }
        }

        if (track == null)
        {
            CurrentIndex = -1;
        }
    }

    public TrackItem? SelectByPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        string full = Path.GetFullPath(filePath);
        for (int i = 0; i < Tracks.Count; i++)
        {
            if (string.Equals(Path.GetFullPath(Tracks[i].FilePath), full, StringComparison.OrdinalIgnoreCase))
            {
                SetCurrentTrack(Tracks[i]);
                return Tracks[i];
            }
        }

        return null;
    }

    public void RemoveTrack(TrackItem track)
    {
        int idx = Tracks.IndexOf(track);
        if (idx < 0)
            return;

        Tracks.RemoveAt(idx);
        _shuffleHistory.Clear();

        if (Tracks.Count == 0)
        {
            CurrentIndex = -1;
        }
        else if (idx < CurrentIndex)
        {
            CurrentIndex--;
        }
        else if (idx == CurrentIndex)
        {
            CurrentIndex = -1;
        }
    }

    public void Clear()
    {
        Tracks.Clear();
        _shuffleHistory.Clear();
        CurrentIndex = -1;
    }

    public void SyncFromLibrary(IEnumerable<LibrarySong> songs, string? activePath)
    {
        Tracks.Clear();
        _shuffleHistory.Clear();
        CurrentIndex = -1;

        foreach (LibrarySong s in songs)
        {
            if (!File.Exists(s.FilePath))
                continue;

            var item = new TrackItem
            {
                FilePath = s.FilePath,
                Title = s.Title,
                Artist = s.Artist,
                Album = s.Album,
                Duration = s.Duration,
                FormatTag = s.FormatTag
            };
            Tracks.Add(item);
        }

        if (!string.IsNullOrWhiteSpace(activePath))
        {
            SelectByPath(activePath);
        }
    }

    public TrackItem? GetNextTrack(PlaybackMode mode, bool isShuffle, bool isAutoAdvance)
    {
        if (Tracks.Count == 0)
            return null;

        if (isAutoAdvance && mode == PlaybackMode.SingleLoop && CurrentTrack != null)
        {
            return CurrentTrack;
        }

        if (isShuffle || mode == PlaybackMode.Shuffle)
        {
            if (Tracks.Count == 1)
                return Tracks[0];

            int next;
            do
            {
                next = _random.Next(Tracks.Count);
            } while (next == CurrentIndex);

            return Tracks[next];
        }

        int nextIndex = CurrentIndex + 1;
        if (nextIndex >= Tracks.Count)
        {
            if (isAutoAdvance && mode == PlaybackMode.Sequential)
                return null;
            nextIndex = 0;
        }

        return Tracks[nextIndex];
    }

    public TrackItem? GetPreviousTrack(bool isShuffle)
    {
        if (Tracks.Count == 0)
            return null;

        if (isShuffle)
        {
            while (_shuffleHistory.Count > 0)
            {
                int prevIdx = _shuffleHistory.Pop();
                if (prevIdx >= 0 && prevIdx < Tracks.Count && prevIdx != CurrentIndex)
                {
                    return Tracks[prevIdx];
                }
            }

            if (Tracks.Count > 1)
            {
                int rand;
                do
                {
                    rand = _random.Next(Tracks.Count);
                } while (rand == CurrentIndex);
                return Tracks[rand];
            }
        }

        int target = CurrentIndex <= 0 ? Tracks.Count - 1 : CurrentIndex - 1;
        return Tracks[target];
    }
}