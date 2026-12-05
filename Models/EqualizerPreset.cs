using CommunityToolkit.Mvvm.ComponentModel;

namespace WatchiM.Models;

/// <summary>
/// Named 10-band equalizer preset definition with observable active state.
/// </summary>
public partial class EqualizerPreset : ObservableObject
{
    public string Name { get; }
    public double[] Gains { get; }
    public bool IsCustom { get; }

    [ObservableProperty]
    private bool _isActive;

    public EqualizerPreset(string name, double[] gains, bool isActive = false, bool isCustom = false)
    {
        Name = name;
        Gains = gains;
        _isActive = isActive;
        IsCustom = isCustom;
    }

    public static IReadOnlyList<EqualizerPreset> CreateDefaults() =>
    [
        new("原声", [0, 0, 0, 0, 0, 0, 0, 0, 0, 0], isActive: true),
        new("重低音", [6.0, 5.0, 4.0, 2.0, 0.0, 0.0, 0.0, 1.0, 2.0, 2.0]),
        new("人声", [-2.0, -1.0, 0.0, 2.5, 4.5, 4.5, 3.0, 1.5, 0.0, -1.0]),
        new("清澈", [1.0, 0.0, 0.0, 0.0, 1.0, 2.0, 3.0, 4.0, 4.5, 3.5]),
        new("影院", [5.0, 4.0, 2.0, 0.0, -1.5, 0.0, 2.0, 3.5, 4.0, 3.0])
    ];
}

/// <summary>
/// Serializable user-defined 10-band equalizer preset.
/// </summary>
public sealed class CustomEqualizerPresetData
{
    public string Name { get; set; } = string.Empty;
    public double[] Gains { get; set; } = new double[10];
}