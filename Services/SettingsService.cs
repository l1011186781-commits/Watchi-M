using System.IO;
using System.Text.Json;
using System.Windows;
using WatchiM.Models;
using Screen = System.Windows.Forms.Screen;

namespace WatchiM.Services;

/// <summary>
/// Persists application settings to JSON and validates restored window coordinates against active monitors.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _settingsPath;

    public SettingsService()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string dir = Path.Combine(appData, "Watchi M");
        Directory.CreateDirectory(dir);
        _settingsPath = Path.Combine(dir, "settings.json");
    }

    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
                return new AppSettings();

            string json = File.ReadAllText(_settingsPath);
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            if (settings.EqualizerGains == null || settings.EqualizerGains.Length != 10)
            {
                settings.EqualizerGains = new double[10];
            }
            settings.Volume = Math.Clamp(settings.Volume, 0.0, 1.0);
            settings.VinylSecondsPerRevolution = Math.Clamp(settings.VinylSecondsPerRevolution, 4.0, 16.0);
            settings.PlayerScale = Math.Clamp(settings.PlayerScale <= 0 ? 1.0 : settings.PlayerScale, 0.65, 1.60);
            settings.PlayerFontSize = Math.Clamp(settings.PlayerFontSize <= 0 ? 22.0 : settings.PlayerFontSize, 16.0, 32.0);
            settings.LyricLineSpacing = Math.Clamp(settings.LyricLineSpacing < 0 ? 5.0 : settings.LyricLineSpacing, 0.0, 18.0);
            if (!Enum.IsDefined(settings.LyricDisplayMode))
            {
                settings.LyricDisplayMode = LyricDisplayMode.Classic;
            }
            if (settings.Is3DLyricsEnabled && settings.LyricDisplayMode == LyricDisplayMode.Classic)
            {
                settings.LyricDisplayMode = LyricDisplayMode.UltraTilt3D;
            }
            if (!Enum.IsDefined(settings.VinylSpindleMode))
            {
                settings.VinylSpindleMode = VinylSpindleMode.FrostedCap;
            }
            settings.LibraryWidth = Math.Clamp(settings.LibraryWidth <= 0 ? 900 : settings.LibraryWidth, 780, 1800);
            settings.LibraryHeight = Math.Clamp(settings.LibraryHeight <= 0 ? 580 : settings.LibraryHeight, 520, 1200);
            settings.LibraryFontSize = Math.Clamp(settings.LibraryFontSize <= 0 ? 13.0 : settings.LibraryFontSize, 11.0, 18.0);
            if (!Enum.IsDefined(settings.LibrarySortMode))
            {
                settings.LibrarySortMode = LibrarySortMode.AddedDate;
            }
            settings.LibraryFolders ??= [];
            return settings;
        }
        catch
        {
            return new AppSettings();
        }
    }

    private readonly SemaphoreSlim _saveLock = new(1, 1);

    public void Save(AppSettings settings)
    {
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(settings, JsonOptions);
            File.WriteAllText(_settingsPath, json);
        }
        catch
        {
            // Ignore transient disk write issues during shutdown.
        }
    }

    public async Task SaveAsync(AppSettings settings)
    {
        string json;
        try
        {
            string? dir = Path.GetDirectoryName(_settingsPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            json = JsonSerializer.Serialize(settings, JsonOptions);
        }
        catch
        {
            return;
        }

        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await File.WriteAllTextAsync(_settingsPath, json).ConfigureAwait(false);
        }
        catch
        {
            // Ignore transient disk write issues.
        }
        finally
        {
            _saveLock.Release();
        }
    }

    public static (double Left, double Top) EnsureWithinWorkArea(
        double? savedLeft,
        double? savedTop,
        double windowWidth,
        double windowHeight)
    {
        if (savedLeft.HasValue && savedTop.HasValue &&
            !double.IsNaN(savedLeft.Value) && !double.IsNaN(savedTop.Value))
        {
            var candidate = new Rect(savedLeft.Value, savedTop.Value, windowWidth, windowHeight);
            foreach (Screen screen in Screen.AllScreens)
            {
                var wa = screen.WorkingArea;
                // Convert physical pixels cautiously: check intersection with virtual screen bounds.
                var waRect = new Rect(
                    SystemParameters.VirtualScreenLeft,
                    SystemParameters.VirtualScreenTop,
                    SystemParameters.VirtualScreenWidth,
                    SystemParameters.VirtualScreenHeight);

                if (waRect.IntersectsWith(candidate))
                {
                    double clampedX = Math.Clamp(
                        savedLeft.Value,
                        SystemParameters.VirtualScreenLeft - windowWidth * 0.35,
                        SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - windowWidth * 0.65);
                    double clampedY = Math.Clamp(
                        savedTop.Value,
                        SystemParameters.VirtualScreenTop,
                        SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - windowHeight * 0.65);
                    return (clampedX, clampedY);
                }
            }
        }

        // Default: gracefully centered horizontally, slightly above center vertically on primary work area.
        Rect primary = SystemParameters.WorkArea;
        double left = primary.Left + (primary.Width - windowWidth) * 0.5;
        double top = primary.Top + (primary.Height - windowHeight) * 0.42;
        return (left, top);
    }
}