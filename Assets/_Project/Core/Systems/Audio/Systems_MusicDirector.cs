using UnityEngine;

namespace PoSumo
{
    /// <summary>
    /// Music director stub. Background music is removed across all Po apps;
    /// kept as a disabled component so existing scene/companion wiring stays valid.
    /// </summary>
    public sealed class Systems_MusicDirector : MonoBehaviour
    {
        [Range(0f, 1f)] public float musicVolume = 0f;
        [Tooltip("Retained for inspector compatibility; music playback is disabled.")]
        public float fadeSeconds = 1.8f;
        [Tooltip("Retained for inspector compatibility; music playback is disabled.")]
        public float releaseMultiplier = 1.6f;
        [Tooltip("Retained for inspector compatibility; music playback is disabled.")]
        [Range(0f, 1f)] public float broadcastTensionWeight = 0.45f;

        private void Awake()
        {
            enabled = false;
        }
    }
}
