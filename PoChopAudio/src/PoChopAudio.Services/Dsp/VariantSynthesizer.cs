namespace PoChopAudio.Services.Dsp;

/// <summary>
/// Generates natural micro-varied voice takes from a single recorded clip (item #14) so one take
/// can populate all 5 PoSumo voice-bank variants (<c>_1.wav</c> .. <c>_5.wav</c>) using subtle
/// pitch and timing modulation without sounding robotic.
/// </summary>
public static class VariantSynthesizer
{
    /// <summary>Default pitch ratios for PoSumo's 5 voice variants (variant 1 is the untouched original).</summary>
    public static readonly double[] DefaultPitchRatios = [1.000, 1.032, 0.968, 1.055, 0.945];

    /// <summary>Default amplitude micro-tilts (in linear gain) paired with <see cref="DefaultPitchRatios"/>.</summary>
    public static readonly float[] DefaultGainTilts = [1.00f, 0.98f, 1.02f, 0.96f, 1.01f];

    /// <summary>
    /// Synthesizes <paramref name="variantCount"/> variations (clamped to 1..5). Variant 0 is the
    /// original samples copied verbatim; variants 1..N-1 are cubic-Hermite pitch-resampled and
    /// subtly envelope-shaped.
    /// </summary>
    public static IReadOnlyList<float[]> SynthesizeVariants(
        ReadOnlySpan<float> source,
        int channels,
        int variantCount = 5)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        var count = Math.Clamp(variantCount, 1, DefaultPitchRatios.Length);
        var results = new List<float[]>(count);

        for (var i = 0; i < count; i++)
        {
            if (i == 0 || source.Length == 0)
            {
                results.Add(source.ToArray());
                continue;
            }

            results.Add(ResampleHermite(source, channels, DefaultPitchRatios[i], DefaultGainTilts[i]));
        }

        return results;
    }

    /// <summary>
    /// Resamples interleaved PCM by <paramref name="pitchRatio"/> (&gt;1 raises pitch &amp; slightly
    /// shortens duration, &lt;1 lowers pitch) using 4-point cubic Hermite interpolation.
    /// </summary>
    public static float[] ResampleHermite(ReadOnlySpan<float> source, int channels, double pitchRatio, float gain = 1f)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pitchRatio);

        var srcFrames = source.Length / channels;
        if (srcFrames < 2)
        {
            return source.ToArray();
        }

        var dstFrames = Math.Max(2, (int)Math.Round(srcFrames / pitchRatio));
        var output = new float[dstFrames * channels];

        for (var df = 0; df < dstFrames; df++)
        {
            var srcPos = df * pitchRatio;
            var i1 = (int)Math.Floor(srcPos);
            var frac = (float)(srcPos - i1);

            var i0 = Math.Clamp(i1 - 1, 0, srcFrames - 1);
            var i1c = Math.Clamp(i1, 0, srcFrames - 1);
            var i2 = Math.Clamp(i1 + 1, 0, srcFrames - 1);
            var i3 = Math.Clamp(i1 + 2, 0, srcFrames - 1);

            for (var ch = 0; ch < channels; ch++)
            {
                var y0 = source[i0 * channels + ch];
                var y1 = source[i1c * channels + ch];
                var y2 = source[i2 * channels + ch];
                var y3 = source[i3 * channels + ch];

                var c0 = y1;
                var c1 = 0.5f * (y2 - y0);
                var c2 = y0 - 2.5f * y1 + 2.0f * y2 - 0.5f * y3;
                var c3 = 0.5f * (y3 - y0) + 1.5f * (y1 - y2);

                var sample = ((c3 * frac + c2) * frac + c1) * frac + c0;
                output[df * channels + ch] = Math.Clamp(sample * gain, -1f, 1f);
            }
        }

        return output;
    }
}
