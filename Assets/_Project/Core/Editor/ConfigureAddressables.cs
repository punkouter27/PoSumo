using System.IO;
using System.Text.RegularExpressions;
using PoSumo;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

/// *PoSumo -> Configure Addressables Roster Groups* (item #19):
/// Creates/updates `AddressableAssetSettings` and populates the `PoSumo_Fighters` group with all
/// 8 fighters' `.onnx` models and face sprites under canonical keys (`posumo/fighter/<id>/model`,
/// `posumo/face/<id>/...`) without touching `Resources/` assets so existing `Resources.Load` paths
/// remain 100% intact. Canonical runtime loading uses `Resources/` for audio/tuning and direct
/// serialized refs for the 8 shipped `.onnx` brains; Addressables is optional for DLC/streaming.
public static class ConfigureAddressables
{
    private const string RL_MODELS_ROOT = "Assets/_Project/RL_Models";
    private const string FACES_ROOT = "Assets/_Project/Environments/Art/Faces";
    private const string GROUP_NAME = "PoSumo_Fighters";

    private static readonly Regex FaceMoodRegex = new Regex(
        @"^([A-Za-z0-9]+)_(Neutral|(?:Happy|Angry|Hurt|Insult|Celebrate)_([1-5]))\.png$",
        RegexOptions.Compiled);

    [MenuItem("PoSumo/Configure Addressables Roster Groups")]
    public static void ConfigureRosterGroups()
    {
        AddressableAssetSettings settings = AddressableAssetSettingsDefaultObject.Settings;
        if (settings == null)
        {
            settings = AddressableAssetSettingsDefaultObject.GetSettings(true);
        }
        if (settings == null)
        {
            Debug.LogError("ADDRESSABLES CONFIG RESULT: FAIL — could not create AddressableAssetSettings.");
            return;
        }

        AddressableAssetGroup group = settings.FindGroup(GROUP_NAME);
        if (group == null)
        {
            group = settings.CreateGroup(
                GROUP_NAME,
                setAsDefaultGroup: false,
                readOnly: false,
                postEvent: false,
                schemasToCopy: null,
                typeof(BundledAssetGroupSchema),
                typeof(ContentUpdateGroupSchema));
        }
        else
        {
            // Prune any stale entries (e.g. removed fighters) so zero dangling GUIDs remain.
            var existing = new System.Collections.Generic.List<AddressableAssetEntry>(group.entries);
            foreach (AddressableAssetEntry old in existing)
            {
                settings.RemoveAssetEntry(old.guid, false);
            }
        }

        settings.AddLabel("fighter-model", false);
        settings.AddLabel("fighter-face", false);

        int modelsAdded = 0;
        if (Directory.Exists(RL_MODELS_ROOT))
        {
            foreach (string dir in Directory.GetDirectories(RL_MODELS_ROOT))
            {
                string folderName = Path.GetFileName(dir);
                int idx = folderName.IndexOf("_v");
                string fighterId = (idx > 0 ? folderName.Substring(0, idx) : folderName).ToLowerInvariant();

                foreach (string onnxPath in Directory.GetFiles(dir, "*.onnx"))
                {
                    string assetPath = onnxPath.Replace('\\', '/');
                    string guid = AssetDatabase.AssetPathToGUID(assetPath);
                    if (string.IsNullOrEmpty(guid)) continue;

                    AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, group, readOnly: false, postEvent: false);
                    entry.address = Systems_AddressableRoster.ModelAddressFor(fighterId);
                    entry.SetLabel("fighter-model", true, true, false);
                    modelsAdded++;
                }
            }
        }

        int facesAdded = 0;
        if (Directory.Exists(FACES_ROOT))
        {
            foreach (string pngPath in Directory.GetFiles(FACES_ROOT, "*.png"))
            {
                string fileName = Path.GetFileName(pngPath);
                Match m = FaceMoodRegex.Match(fileName);
                if (!m.Success) continue;

                string fighterId = m.Groups[1].Value.ToLowerInvariant();
                string moodPart = m.Groups[2].Value;
                string assetPath = pngPath.Replace('\\', '/');
                string guid = AssetDatabase.AssetPathToGUID(assetPath);
                if (string.IsNullOrEmpty(guid)) continue;

                string address = moodPart == "Neutral"
                    ? Systems_AddressableRoster.FaceAddressFor(fighterId, Systems_FighterMood.Neutral, 1)
                    : $"posumo/face/{fighterId}/{moodPart.Replace('_', '-').ToLowerInvariant()}";

                AddressableAssetEntry entry = settings.CreateOrMoveEntry(guid, group, readOnly: false, postEvent: false);
                entry.address = address;
                entry.SetLabel("fighter-face", true, true, false);
                facesAdded++;
            }
        }

        settings.SetDirty(AddressableAssetSettings.ModificationEvent.BatchModification, null, true, true);
        AssetDatabase.SaveAssets();
        Debug.Log($"ADDRESSABLES CONFIG RESULT: OK | group={GROUP_NAME} | models={modelsAdded} | faces={facesAdded}");
    }
}
