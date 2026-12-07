using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PoChopAudio.Services.Chop;

/// <summary>Location of the optional Silero VAD ONNX model (item #16).</summary>
public sealed record VadModelOptions(string ModelPath);

/// <summary>
/// Neural Voice Activity Detector backed by <c>silero_vad.onnx</c> via <c>Microsoft.ML.OnnxRuntime</c>.
/// Follows PoChopAudio's probe-report-degrade rule: if the ONNX file is absent, <see cref="IsAvailable"/>
/// is false and callers seamlessly fall back to <see cref="SegmentDetector"/>.
/// </summary>
public sealed class SileroVadDetector : IDisposable
{
    public const int TargetSampleRate = 16000;
    public const int WindowSamples = 512; // 32 ms at 16 kHz (Silero VAD v5 standard window)
    private const int StateSize = 128;

    private readonly string _modelPath;
    private readonly ILogger<SileroVadDetector> _logger;
    private readonly Lazy<InferenceSession?> _session;

    public SileroVadDetector(VadModelOptions options, ILogger<SileroVadDetector> logger)
    {
        _modelPath = options.ModelPath;
        _logger = logger;
        _session = new Lazy<InferenceSession?>(CreateSession, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public bool IsAvailable => _session.Value is not null;

    /// <summary>
    /// Computes per-window speech probabilities [0..1] for mono/interleaved audio, or returns an
    /// empty array if the model is unavailable.
    /// </summary>
    public float[] ScoreSpeechProbabilities(ReadOnlySpan<float> samples, int sampleRate, int channels)
    {
        var session = _session.Value;
        if (session is null || samples.Length == 0 || sampleRate <= 0 || channels <= 0)
        {
            return [];
        }

        var mono16k = ResampleToMono16k(samples, sampleRate, channels);
        var windowCount = mono16k.Length / WindowSamples;
        if (windowCount == 0)
        {
            return [];
        }

        var probabilities = new float[windowCount];
        var state = new float[2 * 1 * StateSize];
        var srTensor = new DenseTensor<long>(new long[] { TargetSampleRate }, new[] { 1 });

        var inputName = session.InputMetadata.Keys.FirstOrDefault(k => k.Equals("input", StringComparison.OrdinalIgnoreCase))
            ?? session.InputMetadata.Keys.First();
        var stateName = session.InputMetadata.Keys.FirstOrDefault(k => k.Contains("state", StringComparison.OrdinalIgnoreCase));
        var srName = session.InputMetadata.Keys.FirstOrDefault(k => k.Equals("sr", StringComparison.OrdinalIgnoreCase));

        for (var w = 0; w < windowCount; w++)
        {
            var chunk = new float[WindowSamples];
            Array.Copy(mono16k, w * WindowSamples, chunk, 0, WindowSamples);

            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(inputName, new DenseTensor<float>(chunk, new[] { 1, WindowSamples })),
            };

            if (stateName is not null)
            {
                inputs.Add(NamedOnnxValue.CreateFromTensor(stateName, new DenseTensor<float>(state, new[] { 2, 1, StateSize })));
            }

            if (srName is not null)
            {
                inputs.Add(NamedOnnxValue.CreateFromTensor(srName, srTensor));
            }

            using var outputs = session.Run(inputs);
            var prob = outputs.First().AsEnumerable<float>().FirstOrDefault();
            probabilities[w] = Math.Clamp(prob, 0f, 1f);

            var nextState = outputs.Skip(1).FirstOrDefault();
            if (nextState is not null)
            {
                var nextArr = nextState.AsEnumerable<float>().ToArray();
                if (nextArr.Length == state.Length)
                {
                    state = nextArr;
                }
            }
        }

        return probabilities;
    }

    /// <summary>
    /// Converts per-window probabilities into <see cref="ChopSegment"/> spans respecting
    /// <see cref="ChopOptions.MinSegmentMs"/>, <see cref="ChopOptions.MinGapMs"/>, and padding.
    /// Pure helper so unit tests can verify segmentation logic without requiring the ONNX binary.
    /// </summary>
    public static IReadOnlyList<ChopSegment> SegmentsFromProbabilities(
        ReadOnlySpan<float> probabilities,
        double durationSeconds,
        ChopOptions options,
        float speechThreshold = 0.5f)
    {
        if (probabilities.Length == 0 || durationSeconds <= 0)
        {
            return [];
        }

        const double windowSec = (double)WindowSamples / TargetSampleRate;
        var minGapWindows = Math.Max(1, (int)Math.Round(options.MinGapMs / 1000.0 / windowSec));
        var minSegWindows = Math.Max(1, (int)Math.Round(options.MinSegmentMs / 1000.0 / windowSec));
        var padSec = Math.Max(0, options.PadMs) / 1000.0;

        var rawRuns = new List<(int Start, int End)>();
        var inSpeech = false;
        var runStart = 0;
        var quietCount = 0;

        for (var i = 0; i < probabilities.Length; i++)
        {
            var isSpeech = probabilities[i] >= speechThreshold;
            if (isSpeech)
            {
                if (!inSpeech)
                {
                    inSpeech = true;
                    runStart = i;
                }

                quietCount = 0;
            }
            else if (inSpeech)
            {
                quietCount++;
                if (quietCount >= minGapWindows)
                {
                    var runEnd = i - quietCount + 1;
                    if (runEnd - runStart >= minSegWindows)
                    {
                        rawRuns.Add((runStart, runEnd));
                    }

                    inSpeech = false;
                    quietCount = 0;
                }
            }
        }

        if (inSpeech)
        {
            var runEnd = probabilities.Length - quietCount;
            if (runEnd - runStart >= minSegWindows)
            {
                rawRuns.Add((runStart, runEnd));
            }
        }

        var expected = Math.Max(1, options.ExpectedSegments);
        if (rawRuns.Count > expected)
        {
            rawRuns = [.. rawRuns.OrderByDescending(r => r.End - r.Start).Take(expected).OrderBy(r => r.Start)];
        }

        var segments = new List<ChopSegment>(rawRuns.Count);
        for (var i = 0; i < rawRuns.Count; i++)
        {
            var start = Math.Max(0.0, rawRuns[i].Start * windowSec - padSec);
            var end = Math.Min(durationSeconds, rawRuns[i].End * windowSec + padSec);
            if (i > 0 && start < segments[i - 1].EndSeconds)
            {
                var mid = 0.5 * (start + segments[i - 1].EndSeconds);
                segments[i - 1] = segments[i - 1] with { EndSeconds = mid };
                start = mid;
            }

            segments.Add(new ChopSegment(i + 1, Math.Round(start, 4), Math.Round(end, 4), -6.0));
        }

        return segments;
    }

    internal static float[] ResampleToMono16k(ReadOnlySpan<float> samples, int sampleRate, int channels)
    {
        var srcFrames = samples.Length / channels;
        if (srcFrames == 0)
        {
            return [];
        }

        var ratio = (double)sampleRate / TargetSampleRate;
        var dstFrames = Math.Max(1, (int)Math.Round(srcFrames / ratio));
        var mono = new float[dstFrames];
        for (var i = 0; i < dstFrames; i++)
        {
            var srcFrame = Math.Min(srcFrames - 1, (int)(i * ratio));
            float sum = 0;
            for (var ch = 0; ch < channels; ch++)
            {
                sum += samples[srcFrame * channels + ch];
            }

            mono[i] = sum / channels;
        }

        return mono;
    }

    private InferenceSession? CreateSession()
    {
        if (!File.Exists(_modelPath))
        {
            _logger.LogInformation("silero_vad.onnx not found at {Path}; falling back to RMS SegmentDetector.", _modelPath);
            return null;
        }

        try
        {
            var sessionOpts = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                IntraOpNumThreads = 1,
            };
            return new InferenceSession(_modelPath, sessionOpts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to initialize Silero VAD from {Path}; falling back to RMS SegmentDetector.", _modelPath);
            return null;
        }
    }

    public void Dispose()
    {
        if (_session.IsValueCreated)
        {
            _session.Value?.Dispose();
        }
    }
}
