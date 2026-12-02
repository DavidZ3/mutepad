using MutePad.Core;
using Xunit;

namespace MutePad.Core.Tests;

public class InputCeilingTests
{
    private readonly InputCeiling _ceiling = new();

    [Fact]
    public void Assumes_full_scale_until_learned()
    {
        Assert.Equal(1f, _ceiling.Value);
    }

    [Fact]
    public void Repeated_identical_tops_are_the_clipping_point()
    {
        // The tested codec: clipped readings all at 0.7027 (about -3.1 dBFS)
        _ceiling.Observe(0.5f);
        _ceiling.Observe(0.7027f);
        _ceiling.Observe(0.6f);
        _ceiling.Observe(0.7027f);
        Assert.Equal(1f, _ceiling.Value);  // two hits: not yet
        _ceiling.Observe(0.7027f);
        Assert.Equal(0.7027f, _ceiling.Value);
    }

    [Fact]
    public void Scattered_speech_peaks_learn_nothing()
    {
        float[] peaks = { 0.40f, 0.52f, 0.47f, 0.55f, 0.51f, 0.58f, 0.56f, 0.60f, 0.59f, 0.62f };
        foreach (float p in peaks)
        {
            _ceiling.Observe(p);
        }
        Assert.Equal(1f, _ceiling.Value);
    }

    [Fact]
    public void A_higher_top_restarts_the_count()
    {
        _ceiling.Observe(0.6f);
        _ceiling.Observe(0.6f);
        _ceiling.Observe(0.7f);  // louder: 0.6 wasn't the ceiling
        _ceiling.Observe(0.6f);
        Assert.Equal(1f, _ceiling.Value);
        _ceiling.Observe(0.7f);
        _ceiling.Observe(0.7f);
        Assert.Equal(0.7f, _ceiling.Value);
    }

    [Fact]
    public void A_louder_clip_raises_a_ceiling_learned_too_low()
    {
        for (int i = 0; i < 3; i++)
        {
            _ceiling.Observe(0.6f);
        }
        Assert.Equal(0.6f, _ceiling.Value);
        for (int i = 0; i < 3; i++)
        {
            _ceiling.Observe(0.8f);
        }
        Assert.Equal(0.8f, _ceiling.Value);
    }

    [Fact]
    public void Quiet_tops_and_junk_are_ignored()
    {
        for (int i = 0; i < 5; i++)
        {
            _ceiling.Observe(0.2f);       // under -12 dBFS
            _ceiling.Observe(float.NaN);
            _ceiling.Observe(1.5f);       // impossible pre-gain peak
        }
        Assert.Equal(1f, _ceiling.Value);
    }

    [Fact]
    public void Reset_forgets()
    {
        for (int i = 0; i < 3; i++)
        {
            _ceiling.Observe(0.7f);
        }
        _ceiling.Reset();
        Assert.Equal(1f, _ceiling.Value);
    }
}
