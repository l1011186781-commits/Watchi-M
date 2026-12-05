using CommunityToolkit.Mvvm.ComponentModel;

namespace WatchiM.Models;

/// <summary>
/// Represents one band of the 10-band parametric equalizer.
/// </summary>
public partial class EqualizerBand : ObservableObject
{
    public int Index { get; init; }
    public float Frequency { get; init; }
    public string Label { get; init; } = string.Empty;
    public float Q { get; init; } = 1.414f;

    [ObservableProperty]
    private double _gainDb;

    public Action<int, double>? GainChangedCallback { get; set; }

    partial void OnGainDbChanged(double value)
    {
        GainChangedCallback?.Invoke(Index, value);
    }
}