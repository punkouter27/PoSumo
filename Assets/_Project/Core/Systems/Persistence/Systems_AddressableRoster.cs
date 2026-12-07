using System;
using System.Collections.Generic;
using Unity.InferenceEngine;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;

namespace PoSumo
{
    /// On-demand Unity Addressables roster loader with seamless Resources fallback (item #19).
    /// Enables lazy streaming of fighter ONNX brains, voice clips, and multi-mood face sprites
    /// for smaller WebGL initial downloads while keeping 100% compatibility with existing
    /// `Resources`-backed scenes and EditMode tests.
    public sealed class Systems_AddressableRoster : MonoBehaviour
    {
        public const string MODEL_KEY_PREFIX = "posumo/fighter/";
        public const string VOICE_KEY_PREFIX = "posumo/voice/";
        public const string FACE_KEY_PREFIX = "posumo/face/";

        private static readonly Dictionary<string, AsyncOperationHandle> ActiveHandles =
            new Dictionary<string, AsyncOperationHandle>(StringComparer.OrdinalIgnoreCase);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            foreach (AsyncOperationHandle handle in ActiveHandles.Values)
            {
                if (handle.IsValid()) Addressables.Release(handle);
            }
            ActiveHandles.Clear();
        }

        public static string ModelAddressFor(string fighterId) =>
            $"{MODEL_KEY_PREFIX}{NormalizeId(fighterId)}/model";

        public static string VoiceAddressFor(string fighterId, Systems_FighterMood mood, int level) =>
            $"{VOICE_KEY_PREFIX}{NormalizeId(fighterId)}/{mood.ToString().ToLowerInvariant()}-{Mathf.Clamp(level, 1, 5)}";

        public static string FaceAddressFor(string fighterId, Systems_FighterMood mood, int level) =>
            mood == Systems_FighterMood.Neutral
                ? $"{FACE_KEY_PREFIX}{NormalizeId(fighterId)}/neutral"
                : $"{FACE_KEY_PREFIX}{NormalizeId(fighterId)}/{mood.ToString().ToLowerInvariant()}-{Mathf.Clamp(level, 1, 5)}";

        /// Loads an AudioClip from Addressables when cataloged, falling back immediately to Resources.
        public static void LoadVoiceAsync(
            string fighterId,
            Systems_FighterMood mood,
            int level,
            string resourcesFallbackPath,
            Action<AudioClip> onLoaded)
        {
            string key = VoiceAddressFor(fighterId, mood, level);
            TryLoadWithFallback(key, resourcesFallbackPath, onLoaded);
        }

        /// Loads a fighter ONNX ModelAsset via Addressables when cataloged, with Resources fallback.
        public static void LoadModelAsync(string fighterId, string resourcesFallbackPath, Action<ModelAsset> onLoaded)
        {
            string key = ModelAddressFor(fighterId);
            TryLoadWithFallback(key, resourcesFallbackPath, onLoaded);
        }

        public static void ReleaseAll() => ResetStatics();

        private static void TryLoadWithFallback<T>(string addressKey, string resourcesFallbackPath, Action<T> onLoaded)
            where T : UnityEngine.Object
        {
            if (onLoaded == null) return;

            try
            {
                AsyncOperationHandle<T> handle = Addressables.LoadAssetAsync<T>(addressKey);
                ActiveHandles[addressKey] = handle;
                handle.Completed += op =>
                {
                    if (op.Status == AsyncOperationStatus.Succeeded && op.Result != null)
                    {
                        onLoaded(op.Result);
                        return;
                    }
                    ActiveHandles.Remove(addressKey);
                    T fallback = !string.IsNullOrEmpty(resourcesFallbackPath)
                        ? Resources.Load<T>(resourcesFallbackPath)
                        : null;
                    onLoaded(fallback);
                };
            }
            catch
            {
                T fallback = !string.IsNullOrEmpty(resourcesFallbackPath)
                    ? Resources.Load<T>(resourcesFallbackPath)
                    : null;
                onLoaded(fallback);
            }
        }

        private static string NormalizeId(string raw) =>
            string.IsNullOrWhiteSpace(raw) ? "unknown" : raw.Trim().ToLowerInvariant();
    }
}
