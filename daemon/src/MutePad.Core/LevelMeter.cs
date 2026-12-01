namespace MutePad.Core;

/// <summary>
/// Turns the endpoint's peak meter into the pad's 0..100 ring value: dBFS mapped linearly
/// from <see cref="FloorDb"/> (0) to 0 dB (100), rising instantly and falling at a fixed
/// rate so speech reads as a steady ring instead of flicker.
/// </summary>
public sealed class LevelMeter
{
    public const double FloorDb = -60.0;

    /// <summary>Fall per sample (one sample every <see cref="Protocol.LevelIntervalMs"/>): 100 to 0 in about 0.8 s.</summary>
    public const double FallPerSample = 6.0;

    private double _shown;

    /// <summary>Instant mapping of a linear peak (0..1) to 0..100.</summary>
    public static int ToLevel(float peak)
    {
        if (!(peak > 0f))
        {
            return 0;  // also NaN
        }
        double db = 20.0 * Math.Log10(Math.Min(peak, 1f));
        double level = (db - FloorDb) / -FloorDb * 100.0;
        return (int)Math.Round(Math.Clamp(level, 0.0, 100.0));
    }

    /// <summary>Feed one sample; returns the value to show.</summary>
    public int Sample(float peak)
    {
        _shown = Math.Max(ToLevel(peak), _shown - FallPerSample);
        if (_shown < 0)
        {
            _shown = 0;
        }
        return (int)Math.Round(_shown);
    }

    public void Reset() => _shown = 0;
}
