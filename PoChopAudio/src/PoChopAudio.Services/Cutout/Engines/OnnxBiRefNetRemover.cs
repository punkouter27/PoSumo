using Microsoft.Extensions.Logging;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PoChopAudio.Services.Cutout.Engines;

/// <summary>Location of the optional BiRefNet-lite / MODNet high-res portrait matting ONNX model (item #17).</summary>
public sealed record BiRefNetModelOptions(string ModelPath);

/// <summary>
/// High-resolution on-device portrait matting engine (<c>birefnet_lite.onnx</c> or <c>modnet.onnx</c>)
/// producing cleaner hair and ear alpha edges than <see cref="OnnxU2NetRemover"/>.
/// Automatically inspects the loaded ONNX model's input/output names and spatial resolution, and
/// degrades cleanly to unavailable when the model file is not installed.
/// </summary>
public sealed class OnnxBiRefNetRemover : IBackgroundRemover, IDisposable
{
    private const int DefaultInputSize = 512;
    private static readonly float[] ImageNetMean = [0.485f, 0.456f, 0.406f];
    private static readonly float[] ImageNetStd = [0.229f, 0.224f, 0.225f];

    private readonly string _modelPath;
    private readonly ILogger<OnnxBiRefNetRemover> _logger;
    private readonly Lazy<InferenceSession?> _session;

    public OnnxBiRefNetRemover(BiRefNetModelOptions options, ILogger<OnnxBiRefNetRemover> logger)
    {
        _modelPath = options.ModelPath;
        _logger = logger;
        _session = new Lazy<InferenceSession?>(CreateSession, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public CutoutEngine Engine => CutoutEngine.OnnxBiRefNet;

    public bool IsAvailable => _session.Value is not null;

    public async Task<byte[]> RemoveAsync(byte[] image, int width, int height, CancellationToken cancellationToken)
    {
        var session = _session.Value
            ?? throw new InvalidOperationException(
                "birefnet_lite.onnx is not present. Place it in Content/Models/birefnet_lite.onnx or fall back to OnnxU2Net.");

        cancellationToken.ThrowIfCancellationRequested();

        var mask = await Task.Run(() => InferMask(session, image, width, height), cancellationToken).ConfigureAwait(false);
        return CompositeMask(mask, image);
    }

    private InferenceSession? CreateSession()
    {
        if (!File.Exists(_modelPath))
        {
            _logger.LogInformation("birefnet_lite.onnx not found at {Path}; OnnxBiRefNet engine disabled.", _modelPath);
            return null;
        }

        try
        {
            var opts = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
                IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            };
            return new InferenceSession(_modelPath, opts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load BiRefNet model from {Path}.", _modelPath);
            return null;
        }
    }

    private static float[] InferMask(InferenceSession session, byte[] rgba, int width, int height)
    {
        var inputMeta = session.InputMetadata.First();
        var inputName = inputMeta.Key;
        var dims = inputMeta.Value.Dimensions;
        var inputH = dims.Length >= 4 && dims[2] > 0 ? dims[2] : DefaultInputSize;
        var inputW = dims.Length >= 4 && dims[3] > 0 ? dims[3] : DefaultInputSize;

        var input = new float[3 * inputH * inputW];
        var plane = inputH * inputW;

        for (var y = 0; y < inputH; y++)
        {
            var sy = (y + 0.5) * height / inputH - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sy), 0, height - 1);
            var y1 = Math.Clamp(y0 + 1, 0, height - 1);
            var fy = (float)(sy - y0);

            for (var x = 0; x < inputW; x++)
            {
                var sx = (x + 0.5) * width / inputW - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sx), 0, width - 1);
                var x1 = Math.Clamp(x0 + 1, 0, width - 1);
                var fx = (float)(sx - x0);

                var dst = y * inputW + x;
                for (var c = 0; c < 3; c++)
                {
                    var v00 = rgba[(y0 * width + x0) * 4 + c];
                    var v10 = rgba[(y0 * width + x1) * 4 + c];
                    var v01 = rgba[(y1 * width + x0) * 4 + c];
                    var v11 = rgba[(y1 * width + x1) * 4 + c];
                    var top = v00 + (v10 - v00) * fx;
                    var bot = v01 + (v11 - v01) * fx;
                    var val = (top + (bot - top) * fy) / 255f;
                    input[c * plane + dst] = (val - ImageNetMean[c]) / ImageNetStd[c];
                }
            }
        }

        var tensor = new DenseTensor<float>(input, new[] { 1, 3, inputH, inputW });
        using var results = session.Run(new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) });
        var raw = results.Last().AsEnumerable<float>().ToArray();

        // BiRefNet outputs logits (may lie outside [0, 1]); apply sigmoid when needed.
        var needsSigmoid = raw.Length > 0 && (raw.Min() < -0.05f || raw.Max() > 1.05f);
        var mask = new float[plane];
        for (var i = 0; i < Math.Min(plane, raw.Length); i++)
        {
            var v = needsSigmoid ? 1f / (1f + MathF.Exp(-raw[i])) : raw[i];
            mask[i] = Math.Clamp(v, 0f, 1f);
        }

        return BilinearUpsample(mask, inputW, inputH, width, height);
    }

    internal static float[] BilinearUpsample(float[] mask, int srcW, int srcH, int dstW, int dstH)
    {
        var full = new float[dstW * dstH];
        for (var y = 0; y < dstH; y++)
        {
            var sy = (y + 0.5) * srcH / dstH - 0.5;
            var y0 = Math.Clamp((int)Math.Floor(sy), 0, srcH - 1);
            var y1 = Math.Clamp(y0 + 1, 0, srcH - 1);
            var fy = (float)(sy - y0);

            for (var x = 0; x < dstW; x++)
            {
                var sx = (x + 0.5) * srcW / dstW - 0.5;
                var x0 = Math.Clamp((int)Math.Floor(sx), 0, srcW - 1);
                var x1 = Math.Clamp(x0 + 1, 0, srcW - 1);
                var fx = (float)(sx - x0);

                var m00 = mask[y0 * srcW + x0];
                var m10 = mask[y0 * srcW + x1];
                var m01 = mask[y1 * srcW + x0];
                var m11 = mask[y1 * srcW + x1];
                var top = m00 + (m10 - m00) * fx;
                var bot = m01 + (m11 - m01) * fx;
                full[y * dstW + x] = Math.Clamp(top + (bot - top) * fy, 0f, 1f);
            }
        }

        return full;
    }

    private static byte[] CompositeMask(float[] mask, byte[] rgba)
    {
        var output = (byte[])rgba.Clone();
        for (var i = 0; i < mask.Length; i++)
        {
            output[i * CutoutLimits.AlphaChannels + 3] = (byte)Math.Clamp((int)Math.Round(mask[i] * 255), 0, 255);
        }

        return output;
    }

    public void Dispose()
    {
        if (_session.IsValueCreated)
        {
            _session.Value?.Dispose();
        }
    }
}
