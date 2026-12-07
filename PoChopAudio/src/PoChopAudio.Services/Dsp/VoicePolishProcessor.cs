namespace PoChopAudio.Services.Dsp;

/// <summary>
/// Options controlling automated voice-take polish (item #14): rumble filter, transient de-click,
/// and soft-knee noise gate tuned for PoSumo fighter voice lines.
/// </summary>
public sealed record VoicePolishOptions
{
    /// <summary>High-pass cutoff in Hz to remove desk/mic rumble. 0 disables.</summary>
    public double HighPassHz { get; init; } = 80.0;

    /// <summary>De-click sensitivity multiplier above local median absolute amplitude. 0 disables.</summary>
    public double DeClickSigma { get; init; } = 6.0;

    /// <summary>Noise-gate threshold in dBFS below which room tone is attenuated smoothly. Null disables.</summary>
    public double? NoiseGateDb { get; init; } = -48.0;

    /// <summary>Maximum attenuation applied by the noise gate in dB (negative).</summary>
    public double GateFloorDb { get; init; } = -18.0;
}

/// <summary>
/// Pure-DSP voice cleanup pipeline: 2nd-order Butterworth high-pass, median impulse de-clicker,
/// and soft-knee RMS noise gate. Stateless and host-agnostic so it can run on any float PCM buffer.
/// </summary>
public static class VoicePolishProcessor
{
    /// <summary>Target integrated loudness matched to PoSumo's VoiceGains.asset normalization.</summary>
    public const double PoSumoTargetLufs = -16.0;

    /// <summary>True-peak ceiling preventing clipping in PoSumo's AudioSource mix.</summary>
    public const double PoSumoCeilingDb = -1.0;

    public static float[] Process(ReadOnlySpan<float> samples, int sampleRate, int channels, VoicePolishOptions? options = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);

        var opts = options ?? new VoicePolishOptions();
        var output = samples.ToArray();
        if (output.Length == 0)
        {
            return output;
        }

        if (opts.HighPassHz > 0 && opts.HighPassHz < sampleRate * 0.45)
        {
            ApplyHighPass(output, sampleRate, channels, opts.HighPassHz);
        }

        if (opts.DeClickSigma > 0)
        {
            ApplyDeClick(output, channels, opts.DeClickSigma);
        }

        if (opts.NoiseGateDb is { } gateDb)
        {
            ApplySoftNoiseGate(output, sampleRate, channels, gateDb, opts.GateFloorDb);
        }

        return output;
    }

    private static void ApplyHighPass(float[] buffer, int sampleRate, int channels, double cutoffHz)
    {
        var w0 = 2.0 * Math.PI * cutoffHz / sampleRate;
        var cosW0 = Math.Cos(w0);
        var alpha = Math.Sin(w0) / Math.Sqrt(2.0);

        var b0 = (1.0 + cosW0) * 0.5;
        var b1 = -(1.0 + cosW0);
        var b2 = (1.0 + cosW0) * 0.5;
        var a0 = 1.0 + alpha;
        var a1 = -2.0 * cosW0;
        var a2 = 1.0 - alpha;

        b0 /= a0;
        b1 /= a0;
        b2 /= a0;
        a1 /= a0;
        a2 /= a0;

        for (var ch = 0; ch < channels; ch++)
        {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (var i = ch; i < buffer.Length; i += channels)
            {
                double x0 = buffer[i];
                var y0 = b0 * x0 + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
                x2 = x1;
                x1 = x0;
                y2 = y1;
                y1 = y0;
                buffer[i] = (float)y0;
            }
        }
    }

    private static void ApplyDeClick(float[] buffer, int channels, double sigmaThreshold)
    {
        var frames = buffer.Length / channels;
        if (frames < 5)
        {
            return;
        }

        for (var ch = 0; ch < channels; ch++)
        {
            for (var f = 2; f < frames - 2; f++)
            {
                var idx = f * channels + ch;
                var prev2 = buffer[(f - 2) * channels + ch];
                var prev1 = buffer[(f - 1) * channels + ch];
                var curr = buffer[idx];
                var next1 = buffer[(f + 1) * channels + ch];
                var next2 = buffer[(f + 2) * channels + ch];

                var predicted = 0.5f * (prev1 + next1);
                var residual = MathF.Abs(curr - predicted);
                var localScale = 0.25f * (MathF.Abs(prev2 - prev1) + MathF.Abs(prev1 - next1) + MathF.Abs(next1 - next2)) + 1e-4f;
                if (residual > localScale * (float)sigmaThreshold && MathF.Abs(curr) > 0.15f)
                {
                    buffer[idx] = predicted;
                }
            }
        }
    }

    private static void ApplySoftNoiseGate(float[] buffer, int sampleRate, int channels, double thresholdDb, double floorDb)
    {
        var thresholdLin = Math.Pow(10.0, thresholdDb / 20.0);
        var floorLin = Math.Pow(10.0, Math.Min(0.0, floorDb) / 20.0);
        var attackCoeff = Math.Exp(-1.0 / Math.Max(1.0, sampleRate * 0.004));
        var releaseCoeff = Math.Exp(-1.0 / Math.Max(1.0, sampleRate * 0.045));

        double env = 0;
        double gain = 1.0;
        var frames = buffer.Length / channels;
        for (var f = 0; f < frames; f++)
        {
            double frameEnergy = 0;
            for (var ch = 0; ch < channels; ch++)
            {
                var s = buffer[f * channels + ch];
                frameEnergy += s * s;
            }

            var rms = Math.Sqrt(frameEnergy / channels);
            env = rms > env ? attackCoeff * env + (1.0 - attackCoeff) * rms : releaseCoeff * env + (1.0 - releaseCoeff) * rms;

            var ratio = env / Math.Max(1e-9, thresholdLin);
            var targetGain = ratio >= 1.0 ? 1.0 : floorLin + (1.0 - floorLin) * (ratio * ratio);
            gain = targetGain > gain
                ? attackCoeff * gain + (1.0 - attackCoeff) * targetGain
                : releaseCoeff * gain + (1.0 - releaseCoeff) * targetGain;

            var g = (float)gain;
            for (var ch = 0; ch < channels; ch++)
            {
                buffer[f * channels + ch] *= g;
            }
        }
    }
}
