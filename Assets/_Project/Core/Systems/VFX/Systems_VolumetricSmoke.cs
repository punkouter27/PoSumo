using UnityEngine;

namespace PoSumo
{
    /// Spawns and modulates the bounded 6-step Volumetric Tsuriyane God-Ray & Drifting Smoke
    /// plane above the dohyo (Polish item #14). Scales subtly with `Systems_CrowdMomentum` so
    /// arena atmosphere thickens during heated bouts. Presentation only.
    public sealed class Systems_VolumetricSmoke : MonoBehaviour
    {
        private static readonly int DensityId = Shader.PropertyToID("_Density");

        [Range(0f, 1f)] public float baseDensity = 0.48f;
        [Range(0f, 0.5f)] public float crowdBoost = 0.25f;

        private Material _mat;
        private Systems_CrowdMomentum _crowd;
        private Systems_GameMatchManager _manager;

        private void Start()
        {
            Shader sh = Shader.Find("PoSumo/VolumetricArenaSmoke")
                ?? Resources.Load<Shader>("Shaders/PoSumo_VolumetricArenaSmoke");
            if (sh == null)
            {
                enabled = false;
                return;
            }

            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            _crowd = FindAnyObjectByType<Systems_CrowdMomentum>();
            Vector3 home = _manager != null ? _manager.transform.position : Vector3.zero;

            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "VolumetricTsuriyaneSmoke";
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.SetParent(transform, false);
            go.transform.position = home + new Vector3(0f, 2.85f, 0f);
            go.transform.localScale = new Vector3(11.5f, 5.8f, 1f);

            _mat = new Material(sh);
            _mat.SetFloat(DensityId, baseDensity);
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = _mat;
            mr.sortingOrder = 16;
        }

        private void LateUpdate()
        {
            if (_mat == null) return;
            float hype = _crowd != null ? _crowd.Support01 : 0f;
            float tierScale = Application.isMobilePlatform ? 0.72f : 1.0f;
            _mat.SetFloat(DensityId, Mathf.Clamp01((baseDensity + hype * crowdBoost) * tierScale));
        }

        private void OnDestroy()
        {
            if (_mat != null) Destroy(_mat);
        }
    }
}
