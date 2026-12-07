using Microsoft.Extensions.Logging.Abstractions;
using PoChopAudio.Services.Chop;
using PoChopAudio.Services.Cutout;
using PoChopAudio.Services.Cutout.Engines;
using PoChopAudio.Services.Dsp;
using PoChopAudio.Services.Export;
using Xunit;

namespace PoChopAudio.Unit;

public sealed class PluginsAndFeaturesTests
{
    [Fact]
    public void VoicePolishProcessor_RemovesClickSpikeAndSuppressesLowRoomTone()
    {
        const int sr = 16000;
        var samples = new float[sr / 2];
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = i < sr / 4
                ? 0.001f * MathF.Sin(2f * MathF.PI * 300f * i / sr) // quiet room tone
                : 0.4f * MathF.Sin(2f * MathF.PI * 440f * i / sr);  // loud voice
        }

        // Inject a sharp 1-sample click
        samples[sr / 4 + 200] = 0.99f;

        var polished = VoicePolishProcessor.Process(samples, sr, 1);
        Assert.Equal(samples.Length, polished.Length);
        Assert.True(MathF.Abs(polished[sr / 4 + 200]) < 0.75f, "Single-sample click should be suppressed.");
        Assert.True(MathF.Abs(polished[sr / 8]) < 0.0008f, "Quiet room tone should be gated down.");
    }

    [Fact]
    public void VariantSynthesizer_ProducesFiveDistinctVariantsWithUntouchedFirstTake()
    {
        var source = new float[1600];
        for (var i = 0; i < source.Length; i++)
        {
            source[i] = 0.5f * MathF.Sin(2f * MathF.PI * 220f * i / 16000f);
        }

        var variants = VariantSynthesizer.SynthesizeVariants(source, channels: 1, variantCount: 5);
        Assert.Equal(5, variants.Count);
        Assert.Equal(source, variants[0]);
        Assert.NotEqual(variants[0].Length, variants[1].Length);
        Assert.NotEqual(variants[1].Length, variants[2].Length);
    }

    [Fact]
    public void SileroVadDetector_DegradesWhenModelMissingAndSegmentsProbabilitiesCleanly()
    {
        using var vad = new SileroVadDetector(
            new VadModelOptions(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".onnx")),
            NullLogger<SileroVadDetector>.Instance);
        Assert.False(vad.IsAvailable);

        // 100 windows * 32 ms = 3.2 s; two clean speech bursts separated by silence.
        var probs = new float[100];
        for (var i = 5; i < 25; i++)
        {
            probs[i] = 0.9f;
        }

        for (var i = 55; i < 80; i++)
        {
            probs[i] = 0.85f;
        }

        var segments = SileroVadDetector.SegmentsFromProbabilities(
            probs,
            durationSeconds: 3.2,
            new ChopOptions { ExpectedSegments = 2, MinGapMs = 200, MinSegmentMs = 150, PadMs = 20 });

        Assert.Equal(2, segments.Count);
        Assert.True(segments[0].EndSeconds < segments[1].StartSeconds);
    }

    [Fact]
    public void BiRefNetRemover_DegradesCleanlyWhenModelMissingAndUpsamplesBilinear()
    {
        using var remover = new OnnxBiRefNetRemover(
            new BiRefNetModelOptions(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".onnx")),
            NullLogger<OnnxBiRefNetRemover>.Instance);
        Assert.False(remover.IsAvailable);
        Assert.Equal(CutoutEngine.OnnxBiRefNet, remover.Engine);

        var upsampled = OnnxBiRefNetRemover.BilinearUpsample([0f, 1f, 0f, 1f], 2, 2, 4, 4);
        Assert.Equal(16, upsampled.Length);
        Assert.All(upsampled, v => Assert.InRange(v, 0f, 1f));
    }

    [Fact]
    public void PoSumoBridgeExporter_PublishesValidVoiceAndFaceAndUpdatesManifest()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "posumo_bridge_" + Guid.NewGuid().ToString("N"));
        try
        {
            var voiceRoot = Path.Combine(tempRoot, "Assets", "_Project", "Data", "Resources", "Audio", "Voice");
            Directory.CreateDirectory(voiceRoot);
            File.WriteAllText(
                Path.Combine(voiceRoot, "voices.json"),
                """
                {
                  "schema": "po-voice-manifest/1",
                  "characters": [
                    {
                      "id": "matt",
                      "clips": {
                        "angry": [
                          { "level": 3, "file": "matt/angry-3.wav", "exists": false }
                        ]
                      }
                    }
                  ]
                }
                """);

            var voiceOutcome = PoSumoBridgeExporter.PublishVoiceClip(tempRoot, "Matt", "angry", 3, [1, 2, 3, 4]);
            Assert.True(voiceOutcome.IsSuccess);
            Assert.True(voiceOutcome.Value!.ManifestUpdated);
            Assert.True(File.Exists(Path.Combine(voiceRoot, "matt", "angry-3.wav")));

            var manifestText = File.ReadAllText(Path.Combine(voiceRoot, "voices.json"));
            Assert.Contains("\"exists\": true", manifestText, StringComparison.Ordinal);
            Assert.Contains("matt/angry-3.wav", manifestText, StringComparison.Ordinal);

            var faceOutcome = PoSumoBridgeExporter.PublishFacePng(tempRoot, "Matt", [137, 80, 78, 71], "Celebrate", 5);
            Assert.True(faceOutcome.IsSuccess);
            Assert.True(File.Exists(Path.Combine(tempRoot, "Assets", "_Project", "Environments", "Art", "Faces", "Matt_Celebrate_5.png")));

            var parsed = PoSumoBridgeExporter.ParseStemMetadata("Kim_Celebrate_5.wav");
            Assert.Equal(("Kim", "celebrate", 5), parsed);
            Assert.Equal(tempRoot, PoSumoBridgeExporter.TryLocatePoSumoRoot(voiceRoot));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
