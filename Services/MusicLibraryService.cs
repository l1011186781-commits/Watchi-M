using System.IO;
using System.Text.Json;
using System.Threading.Channels;
using WatchiM.Audio;
using WatchiM.Models;

namespace WatchiM.Services;

/// <summary>
/// Indexes local music folders using Parallel.ForEachAsync + Channel&lt;T&gt; + 50ms PeriodicTimer
/// so startup hydration and large folder scans never block the UI thread.
/// </summary>
public sealed class MusicLibraryService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly MetadataService _metadataService;
    private readonly string _libraryPath;
    private readonly string _coverCacheDir;
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private Task? _hydrationTask;

    public LibraryData Data { get; private set; } = new();

    public MusicLibraryService(MetadataService metadataService)
    {
        _metadataService = metadataService;
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string rootDir = Path.Combine(appData, "Watchi M");
        Directory.CreateDirectory(rootDir);
        _libraryPath = Path.Combine(rootDir, "library.json");
        _coverCacheDir = Path.Combine(rootDir, "covers");
        Directory.CreateDirectory(_coverCacheDir);
    }

    public void Load()
    {
        try
        {
            if (!File.Exists(_libraryPath))
            {
                Data = new LibraryData();
                return;
            }

            string json = File.ReadAllText(_libraryPath);
            Data = JsonSerializer.Deserialize<LibraryData>(json, JsonOptions) ?? new LibraryData();
            Data.Folders ??= [];
            Data.Songs ??= [];
            Data.Playlists ??= [];
        }
        catch
        {
            Data = new LibraryData();
        }
    }

    public Task LoadAndHydrateAsync(
        Action<IReadOnlyList<LibrarySong>> onBatchReady,
        Action<LibraryData> onIndexLoaded,
        CancellationToken cancellationToken = default)
    {
        Task task = LoadAndHydrateCoreAsync(onBatchReady, onIndexLoaded, cancellationToken);
        _hydrationTask = task;
        return task;
    }

    private async Task LoadAndHydrateCoreAsync(
        Action<IReadOnlyList<LibrarySong>> onBatchReady,
        Action<LibraryData> onIndexLoaded,
        CancellationToken cancellationToken = default)
    {
        LibraryData loaded = await Task.Run(async () =>
        {
            try
            {
                if (!File.Exists(_libraryPath))
                    return new LibraryData();

                string json = await File.ReadAllTextAsync(_libraryPath, cancellationToken).ConfigureAwait(false);
                LibraryData data = JsonSerializer.Deserialize<LibraryData>(json, JsonOptions) ?? new LibraryData();
                data.Folders ??= [];
                data.Songs ??= [];
                data.Playlists ??= [];
                return data;
            }
            catch
            {
                return new LibraryData();
            }
        }, cancellationToken).ConfigureAwait(false);

        Data = loaded;
        onIndexLoaded(loaded);

        if (loaded.Songs.Count == 0)
            return;

        var rawSongs = loaded.Songs.ToList();
        var validatedChannel = Channel.CreateUnbounded<LibrarySong>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });
        var validSongsBag = new System.Collections.Concurrent.ConcurrentBag<LibrarySong>();

        Task producer = Task.Run(async () =>
        {
            try
            {
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CancellationToken = cancellationToken
                };

                await Parallel.ForEachAsync(
                    rawSongs.Select((song, idx) => (song, idx)),
                    parallelOptions,
                    async (entry, ct) =>
                    {
                        LibrarySong song = entry.song;
                        if (string.IsNullOrWhiteSpace(song.FilePath) || !File.Exists(song.FilePath))
                            return;

                        if (song.CustomOrder == 0 && entry.idx > 0)
                        {
                            song.CustomOrder = entry.idx;
                        }

                        if (song.FileSizeBytes <= 0 || song.AddedAtUtc == default)
                        {
                            try
                            {
                                var fi = new FileInfo(song.FilePath);
                                if (song.FileSizeBytes <= 0) song.FileSizeBytes = fi.Length;
                                if (song.AddedAtUtc == default) song.AddedAtUtc = fi.CreationTimeUtc;
                            }
                            catch
                            {
                                if (song.AddedAtUtc == default) song.AddedAtUtc = DateTime.UtcNow;
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(song.CoverCachePath) &&
                            !song.CoverCachePath.EndsWith("_hd.png", StringComparison.OrdinalIgnoreCase))
                        {
                            string hdCandidate = Path.Combine(
                                _coverCacheDir,
                                Path.GetFileNameWithoutExtension(song.CoverCachePath) + "_hd.png");
                            if (File.Exists(hdCandidate))
                            {
                                song.CoverCachePath = hdCandidate;
                            }
                        }

                        song.CoverThumbnail = MetadataService.LoadThumbnail(song.CoverCachePath);
                        validSongsBag.Add(song);
                        await validatedChannel.Writer.WriteAsync(song, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);
            }
            finally
            {
                validatedChannel.Writer.TryComplete();
            }
        }, cancellationToken);

        await DrainChannelIn50MsBatchesAsync(
            validatedChannel.Reader,
            onBatchReady,
            cancellationToken).ConfigureAwait(false);

        await producer.ConfigureAwait(false);
        loaded.Songs = validSongsBag.OrderBy(s => s.CustomOrder).ToList();
    }

    public void Save()
    {
        _ = SaveAsync();
    }

    public async Task SaveAsync()
    {
        string snapshotJson;
        try
        {
            snapshotJson = JsonSerializer.Serialize(Data, JsonOptions);
        }
        catch
        {
            return;
        }

        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await File.WriteAllTextAsync(_libraryPath, snapshotJson).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient disk write errors.
        }
        finally
        {
            _saveLock.Release();
        }
    }

    /// <summary>
    /// Upgrades legacy 96px cover caches to 320px HD thumbnails in parallel background threads.
    /// </summary>
    public async Task<bool> UpgradeLegacyThumbnailsAsync(CancellationToken cancellationToken = default)
    {
        List<LibrarySong> legacySongs = Data.Songs
            .Where(s => !string.IsNullOrWhiteSpace(s.CoverCachePath) &&
                        !s.CoverCachePath.EndsWith("_hd.png", StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(s.FilePath))
            .ToList();

        if (legacySongs.Count == 0)
            return false;

        int upgradedCount = 0;
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount / 2),
            CancellationToken = cancellationToken
        };

        await Parallel.ForEachAsync(legacySongs, parallelOptions, (song, _) =>
        {
            string? hdPath = _metadataService.SaveThumbnailToCache(song.FilePath, _coverCacheDir);
            if (!string.IsNullOrWhiteSpace(hdPath))
            {
                song.CoverCachePath = hdPath;
                song.CoverThumbnail = MetadataService.LoadThumbnail(hdPath);
                Interlocked.Increment(ref upgradedCount);
            }
            return ValueTask.CompletedTask;
        }).ConfigureAwait(false);

        if (upgradedCount > 0)
        {
            await SaveAsync().ConfigureAwait(false);
            return true;
        }

        return false;
    }

    public async Task<IReadOnlyList<LibrarySong>> ScanFoldersAsync(
        IEnumerable<string> folders,
        Action<IReadOnlyList<LibrarySong>, int>? onBatchAdded = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        // Wait for startup index load/hydration if still in flight so Data.Songs cannot be overwritten.
        if (_hydrationTask != null && !_hydrationTask.IsCompleted)
        {
            try { await _hydrationTask.ConfigureAwait(false); } catch { }
        }
        List<string> targetFolders = folders
            .Where(f => !string.IsNullOrWhiteSpace(f) && Directory.Exists(f))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (string folder in targetFolders)
        {
            if (!Data.Folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
            {
                Data.Folders.Add(folder);
            }
        }

        var existingPaths = new HashSet<string>(
            Data.Songs.Select(s => Path.GetFullPath(s.FilePath)),
            StringComparer.OrdinalIgnoreCase);

        List<string> pendingFiles = await Task.Run(() =>
        {
            var found = new List<string>();
            foreach (string folder in targetFolders)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    foreach (string rawFile in Directory
                        .EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                        .Where(AudioDecoderFactory.IsSupportedAudioFile)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
                    {
                        string full = Path.GetFullPath(rawFile);
                        if (existingPaths.Add(full))
                        {
                            found.Add(full);
                        }
                    }
                }
                catch
                {
                    // Skip unreadable directories.
                }
            }
            return found;
        }, cancellationToken).ConfigureAwait(false);

        if (pendingFiles.Count == 0)
        {
            await SaveAsync().ConfigureAwait(false);
            return Array.Empty<LibrarySong>();
        }

        var songChannel = Channel.CreateUnbounded<LibrarySong>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        int processedCount = 0;
        var allAdded = new List<LibrarySong>(pendingFiles.Count);

        Task producer = Task.Run(async () =>
        {
            try
            {
                var parallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CancellationToken = cancellationToken
                };

                await Parallel.ForEachAsync(pendingFiles, parallelOptions, async (file, ct) =>
                {
                    LibrarySong song = _metadataService.ReadLibrarySong(file, _coverCacheDir);
                    await songChannel.Writer.WriteAsync(song, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
            finally
            {
                songChannel.Writer.TryComplete();
            }
        }, cancellationToken);

        await DrainChannelIn50MsBatchesAsync(
            songChannel.Reader,
            batch =>
            {
                allAdded.AddRange(batch);
                processedCount += batch.Count;
                onBatchAdded?.Invoke(batch, processedCount);
                progress?.Report(processedCount);
            },
            cancellationToken).ConfigureAwait(false);

        await producer.ConfigureAwait(false);

        if (allAdded.Count > 0)
        {
            int nextOrder = Data.Songs.Count > 0 ? Data.Songs.Max(s => s.CustomOrder) + 1 : 0;
            foreach (LibrarySong s in allAdded)
            {
                s.CustomOrder = nextOrder++;
            }
            Data.Songs.AddRange(allAdded);
        }

        await SaveAsync().ConfigureAwait(false);
        return allAdded;
    }

    private static async Task DrainChannelIn50MsBatchesAsync<T>(
        ChannelReader<T> reader,
        Action<IReadOnlyList<T>> handleBatch,
        CancellationToken cancellationToken)
    {
        var batchBuffer = new List<T>(64);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(50));

        while (!cancellationToken.IsCancellationRequested)
        {
            while (reader.TryRead(out T? item))
            {
                batchBuffer.Add(item);
            }

            if (batchBuffer.Count > 0)
            {
                handleBatch(batchBuffer.ToArray());
                batchBuffer.Clear();
            }

            if (reader.Completion.IsCompleted)
                break;

            try
            {
                if (!await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                    break;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        while (reader.TryRead(out T? tailItem))
        {
            batchBuffer.Add(tailItem);
        }

        if (batchBuffer.Count > 0)
        {
            handleBatch(batchBuffer.ToArray());
            batchBuffer.Clear();
        }
    }

    public void MoveSongOrder(LibrarySong song, int delta, CustomPlaylist? activePlaylist)
    {
        string full = Path.GetFullPath(song.FilePath);
        if (activePlaylist != null)
        {
            int idx = activePlaylist.SongPaths.FindIndex(
                p => string.Equals(Path.GetFullPath(p), full, StringComparison.OrdinalIgnoreCase));
            if (idx < 0)
                return;

            int target = Math.Clamp(idx + delta, 0, activePlaylist.SongPaths.Count - 1);
            if (target == idx)
                return;

            string item = activePlaylist.SongPaths[idx];
            activePlaylist.SongPaths.RemoveAt(idx);
            activePlaylist.SongPaths.Insert(target, item);
            Save();
            return;
        }

        List<LibrarySong> ordered = Data.Songs.OrderBy(s => s.CustomOrder).ToList();
        int songIdx = ordered.IndexOf(song);
        if (songIdx < 0)
            return;

        int swapIdx = Math.Clamp(songIdx + delta, 0, ordered.Count - 1);
        if (swapIdx == songIdx)
            return;

        ordered.RemoveAt(songIdx);
        ordered.Insert(swapIdx, song);
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].CustomOrder = i;
        }
        Save();
    }

    public void RemoveSongFromLibrary(LibrarySong song)
    {
        string full = Path.GetFullPath(song.FilePath);
        Data.Songs.RemoveAll(s => string.Equals(Path.GetFullPath(s.FilePath), full, StringComparer.OrdinalIgnoreCase));
        foreach (CustomPlaylist playlist in Data.Playlists)
        {
            playlist.SongPaths.RemoveAll(p => string.Equals(Path.GetFullPath(p), full, StringComparer.OrdinalIgnoreCase));
        }
        Save();
    }

    public CustomPlaylist CreatePlaylist(string name)
    {
        var playlist = new CustomPlaylist
        {
            Name = name.Trim()
        };
        Data.Playlists.Add(playlist);
        Save();
        return playlist;
    }

    public void DeletePlaylist(CustomPlaylist playlist)
    {
        Data.Playlists.RemoveAll(p => p.Id == playlist.Id);
        Save();
    }

    public void AddSongToPlaylist(CustomPlaylist playlist, LibrarySong song)
    {
        string full = Path.GetFullPath(song.FilePath);
        if (!playlist.SongPaths.Any(p => string.Equals(Path.GetFullPath(p), full, StringComparison.OrdinalIgnoreCase)))
        {
            playlist.SongPaths.Add(full);
            Save();
        }
    }

    public void RemoveSongFromPlaylist(CustomPlaylist playlist, LibrarySong song)
    {
        string full = Path.GetFullPath(song.FilePath);
        playlist.SongPaths.RemoveAll(p => string.Equals(Path.GetFullPath(p), full, StringComparer.OrdinalIgnoreCase));
        Save();
    }

    public sealed class LibraryData
    {
        public List<string> Folders { get; set; } = [];
        public List<LibrarySong> Songs { get; set; } = [];
        public List<CustomPlaylist> Playlists { get; set; } = [];
    }
}