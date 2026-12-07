using System;
using PoSumo;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

/// *PoSumo -> Install Rendering Features*: idempotently registers `Systems_RadianceCascadesFeature`
/// (item #1) and `Systems_ClusteredLightsFeature` (item #2) on `Renderer2D.asset`.
public static class InstallRenderFeatures
{
    private const string RENDERER_PATH = "Assets/_Project/Data/Settings/Renderer2D.asset";

    [MenuItem("PoSumo/Install Rendering Features (Radiance + MegaLights)")]
    public static void Install()
    {
        var data = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(RENDERER_PATH);
        if (data == null)
        {
            Debug.LogError($"RENDER FEATURES RESULT: FAIL — no renderer data at {RENDERER_PATH}");
            return;
        }

        int added = 0;
        added += EnsureFeature<Systems_RadianceCascadesFeature>(data, "RadianceCascades2D") ? 1 : 0;
        added += EnsureFeature<Systems_ClusteredLightsFeature>(data, "ClusteredLights2D") ? 1 : 0;

        if (added > 0)
        {
            data.SetDirty();
            EditorUtility.SetDirty(data);
            AssetDatabase.SaveAssets();
        }
        Debug.Log($"RENDER FEATURES RESULT: {added} added, total {data.rendererFeatures.Count} feature(s) on {RENDERER_PATH}");
    }

    private static bool EnsureFeature<T>(ScriptableRendererData data, string assetName) where T : ScriptableRendererFeature
    {
        foreach (ScriptableRendererFeature existing in data.rendererFeatures)
        {
            if (existing is T) return false;
        }

        var feature = ScriptableObject.CreateInstance<T>();
        feature.name = assetName;
        AssetDatabase.AddObjectToAsset(feature, data);

        var serialized = new SerializedObject(data);
        SerializedProperty features = serialized.FindProperty("m_RendererFeatures");
        SerializedProperty map = serialized.FindProperty("m_RendererFeatureMap");
        features.arraySize++;
        features.GetArrayElementAtIndex(features.arraySize - 1).objectReferenceValue = feature;
        if (map != null && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out string _, out long localId))
        {
            map.arraySize++;
            map.GetArrayElementAtIndex(map.arraySize - 1).longValue = localId;
        }
        serialized.ApplyModifiedProperties();
        return true;
    }
}
