namespace MutePad.Core;

/// <summary>
/// Learns where a mic's input really clips. Many USB codecs clip in their analog stage
/// below digital full scale (one tested at about -3 dBFS), so a fixed 0 dBFS threshold
/// never fires for them. Clipping shows up as the same top reading over and over (the
/// clipped samples are identical), while speech peaks scatter; so the ceiling is the top
/// pre-gain peak once it has been hit <see cref="HitsNeeded"/> times. Until then it is
/// assumed to be full scale.
/// </summary>
public sealed class InputCeiling
{
    /// <summary>Readings at least this fraction of the top count as hitting it (-0.03 dB).</summary>
    public const float HitTolerance = 0.9965f;

    /// <summary>Hits on the same top before it is taken as the input's clipping point.</summary>
    public const int HitsNeeded = 3;

    /// <summary>A top quieter than this (-12 dBFS) is loud speech, not a clipping point.</summary>
    public const float MinCeiling = 0.25f;

    private float _top;
    private int _hits;

    /// <summary>The input's clipping point as a linear pre-gain peak (1 until learned).</summary>
    public float Value { get; private set; } = 1f;

    /// <summary>
    /// Feed one pre-gain peak (meter reading divided by the software gain). Leave out
    /// readings the meter clamped at full scale: they say nothing about the input.
    /// </summary>
    public void Observe(float inputPeak)
    {
        if (!(inputPeak >= MinCeiling) || inputPeak > 1f)
        {
            return;  // also NaN
        }
        if (inputPeak * HitTolerance > _top)
        {
            _top = inputPeak;  // a new, clearly higher top: start counting again
            _hits = 1;
        }
        else if (inputPeak >= _top * HitTolerance)
        {
            _top = Math.Max(_top, inputPeak);
            _hits++;
        }
        if (_hits >= HitsNeeded)
        {
            Value = _top;  // also raises a ceiling learned too low
        }
    }

    public void Reset()
    {
        _top = 0f;
        _hits = 0;
        Value = 1f;
    }
}
