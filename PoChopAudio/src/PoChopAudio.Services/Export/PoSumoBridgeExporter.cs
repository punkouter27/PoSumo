using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PoChopAudio.Services.Export;

/// <summary>Result of publishing a voice clip or face headshot directly into a PoSumo workspace (item #19).</summary>
public sealed record PoSumoPublishResult(string WrittenPath, bool ManifestUpdated, string Summary);

/// <summary>
/// One-click automation bridge between PoChopAudio and the PoSumo Unity project (item #19).
/// Writes voice takes into <c>Assets/_Project/Data/Resources/Audio/Voice/&lt;id&gt;/&lt;emotion&gt;-&lt;1-5&gt;.wav</c>,
/// headshots into <c>Assets/_Project/Environments/Art/Faces/&lt;Name&gt;_Neutral.png</c> (or mood level),
/// and keeps <c>voices.json</c> synchronized while enforcing PoSumo's exact <c>naming_audit.py</c> rules.
/// </summary>
public static partial class PoSumoBridgeExporter
{
    private static readonly string[] ValidEmotions = ["angry", "happy", "hurt", "insult", "celebrate"];
    private static readonly JsonSerializerOptions PrettyJson = new() { WriteIndented = true };

    [GeneratedRegex("^[a-z0-9]+$")]
    private static partial Regex LowerIdRegex();

    [GeneratedRegex("^[A-Za-z0-9]+$")]
    private static partial Regex FighterNameRegex();

    /// <summary>
    /// Walks parent directories starting at <paramref name="startDirectory"/> to locate a PoSumo
    /// workspace root containing <c>Assets/_Project/Data/Resources/Audio/Voice</c>.
    /// </summary>
    public static string? TryLocatePoSumoRoot(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return null;
        }

        var dir = new DirectoryInfo(startDirectory);
        for (var depth = 0; depth < 8 && dir is not null; depth++)
        {
            var probe = Path.Combine(dir.FullName, "Assets", "_Project", "Data", "Resources", "Audio", "Voice");
            if (Directory.Exists(probe))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        return null;
    }

    /// <summary>
    /// Extracts fighter name and optional emotion/level from a take stem such as
    /// <c>Matt_Angry</c>, <c>Kim_Celebrate_5</c>, or <c>Nick</c>.
    /// </summary>
    public static (string FighterName, string Emotion, int? Level) ParseStemMetadata(string fileNameOrStem)
    {
        var stem = Path.GetFileNameWithoutExtension(fileNameOrStem).Trim();
        var parts = stem.Split(['_', '-'], StringSplitOptions.RemoveEmptyEntries);
        var fighter = parts.Length > 0 && FighterNameRegex().IsMatch(parts[0]) ? parts[0] : "Matt";
        var emotion = parts.Length > 1 && ValidEmotions.Contains(parts[1].ToLowerInvariant(), StringComparer.Ordinal)
            ? parts[1].ToLowerInvariant()
            : "happy";
        int? level = parts.Length > 2 && int.TryParse(parts[2], out var parsed) && parsed is >= 1 and <= 5
            ? parsed
            : null;
        return (fighter, emotion, level);
    }

    /// <summary>
    /// Publishes a WAV clip directly into PoSumo's standard voice directory and updates <c>voices.json</c>
    /// if present.
    /// </summary>
    public static Outcome<PoSumoPublishResult> PublishVoiceClip(
        string poSumoRepoRoot,
        string fighterName,
        string emotion,
        int level,
        byte[] wavBytes)
    {
        if (string.IsNullOrWhiteSpace(poSumoRepoRoot))
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["repoRoot"] = ["PoSumo repository root is required."] });
        }

        var id = fighterName.Trim().ToLowerInvariant();
        if (!LowerIdRegex().IsMatch(id))
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["fighterName"] = ["Fighter name must be alphanumeric."] });
        }

        var normEmotion = emotion.Trim().ToLowerInvariant();
        if (!ValidEmotions.Contains(normEmotion, StringComparer.Ordinal))
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["emotion"] = [$"Emotion must be one of: {string.Join(", ", ValidEmotions)}."] });
        }

        if (level is < 1 or > 5)
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["level"] = ["Level must be between 1 and 5."] });
        }

        if (wavBytes.Length == 0)
        {
            return Outcome<PoSumoPublishResult>.Empty("WAV buffer is empty.");
        }

        var voiceRoot = Path.Combine(poSumoRepoRoot, "Assets", "_Project", "Data", "Resources", "Audio", "Voice");
        var fighterDir = Path.Combine(voiceRoot, id);
        Directory.CreateDirectory(fighterDir);

        var fileName = $"{normEmotion}-{level}.wav";
        var fullPath = Path.Combine(fighterDir, fileName);
        File.WriteAllBytes(fullPath, wavBytes);

        var manifestPath = Path.Combine(voiceRoot, "voices.json");
        var updated = TryUpdateVoiceManifest(manifestPath, id, normEmotion, level, $"{id}/{fileName}");

        return Outcome<PoSumoPublishResult>.Ok(new PoSumoPublishResult(
            WrittenPath: fullPath,
            ManifestUpdated: updated,
            Summary: $"Published {id}/{fileName} ({wavBytes.Length:N0} bytes){(updated ? " and updated voices.json" : string.Empty)}."));
    }

    /// <summary>
    /// Publishes a transparent PNG headshot directly into PoSumo's <c>Faces/</c> directory using
    /// the naming convention enforced by <c>scripts/naming_audit.py</c>.
    /// </summary>
    public static Outcome<PoSumoPublishResult> PublishFacePng(
        string poSumoRepoRoot,
        string fighterName,
        byte[] pngBytes,
        string? mood = null,
        int? level = null)
    {
        if (string.IsNullOrWhiteSpace(poSumoRepoRoot))
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["repoRoot"] = ["PoSumo repository root is required."] });
        }

        var cleanName = fighterName.Trim();
        if (!FighterNameRegex().IsMatch(cleanName))
        {
            return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["fighterName"] = ["Fighter name must be alphanumeric."] });
        }

        if (pngBytes.Length == 0)
        {
            return Outcome<PoSumoPublishResult>.Empty("PNG buffer is empty.");
        }

        string fileName;
        if (string.IsNullOrWhiteSpace(mood) || mood.Equals("Neutral", StringComparison.OrdinalIgnoreCase))
        {
            fileName = $"{cleanName}_Neutral.png";
        }
        else
        {
            var normMood = char.ToUpperInvariant(mood.Trim()[0]) + mood.Trim()[1..].ToLowerInvariant();
            if (!ValidEmotions.Contains(normMood.ToLowerInvariant(), StringComparer.Ordinal))
            {
                return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["mood"] = [$"Mood must be Neutral or one of: {string.Join(", ", ValidEmotions)}."] });
            }

            var lvl = level ?? 3;
            if (lvl is < 1 or > 5)
            {
                return Outcome<PoSumoPublishResult>.Invalid(new Dictionary<string, string[]> { ["level"] = ["Level must be between 1 and 5."] });
            }

            fileName = $"{cleanName}_{normMood}_{lvl}.png";
        }

        var facesDir = Path.Combine(poSumoRepoRoot, "Assets", "_Project", "Environments", "Art", "Faces");
        Directory.CreateDirectory(facesDir);
        var fullPath = Path.Combine(facesDir, fileName);
        File.WriteAllBytes(fullPath, pngBytes);

        return Outcome<PoSumoPublishResult>.Ok(new PoSumoPublishResult(
            WrittenPath: fullPath,
            ManifestUpdated: false,
            Summary: $"Published {fileName} ({pngBytes.Length:N0} bytes)."));
    }

    private static bool TryUpdateVoiceManifest(string manifestPath, string fighterId, string emotion, int level, string resourceRelPath)
    {
        if (!File.Exists(manifestPath))
        {
            return false;
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(manifestPath)) as JsonObject;
            if (root?["characters"] is not JsonArray characters)
            {
                return false;
            }

            foreach (var node in characters)
            {
                if (node is not JsonObject character)
                {
                    continue;
                }

                var id = character["id"]?.GetValue<string>();
                if (!string.Equals(id, fighterId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (character["clips"] is not JsonObject clips
                    || clips[emotion] is not JsonArray levelEntries)
                {
                    continue;
                }

                foreach (var entryNode in levelEntries)
                {
                    if (entryNode is not JsonObject entry)
                    {
                        continue;
                    }

                    if (entry["level"]?.GetValue<int>() == level)
                    {
                        entry["exists"] = true;
                        entry["file"] = resourceRelPath;
                        File.WriteAllText(manifestPath, root.ToJsonString(PrettyJson));
                        return true;
                    }
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}
