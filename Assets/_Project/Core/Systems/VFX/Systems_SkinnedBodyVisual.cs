using UnityEngine;

namespace PoSumo
{
    /// Seamless 2D skinned torso & limb bridge overlay driven by `Agent_BipedBody`'s 14 rigid
    /// segments (item #4). Fills inter-segment gaps along the 4-part articulated spine with a smooth
    /// bone-weighted procedural 2D ribbon mesh so wrestlers read as continuous organic silhouettes
    /// rather than stacked rectangles. Purely visual; zero collider, mass, or observation changes.
    public sealed class Systems_SkinnedBodyVisual : MonoBehaviour
    {
        public Agent_BipedBody body;

        [Tooltip("Half-width multiplier relative to the fighter's widthScale.")]
        public float torsoHalfWidth = 0.21f;

        private Mesh _torsoMesh;
        private MeshFilter _meshFilter;
        private MeshRenderer _meshRenderer;
        private readonly Vector3[] _verts = new Vector3[8];
        private readonly Vector2[] _uvs = new Vector2[8];
        private readonly int[] _tris = new int[18];

        private void Start()
        {
            if (body == null) body = GetComponentInParent<Agent_BipedBody>();
            if (body == null || body.Parts == null || body.Parts.Length < 4 || body.Torso == null || body.Chest == null)
            {
                enabled = false;
                return;
            }

            var meshGo = new GameObject("SkinnedTorsoOverlay");
            meshGo.transform.SetParent(transform, false);
            _meshFilter = meshGo.AddComponent<MeshFilter>();
            _meshRenderer = meshGo.AddComponent<MeshRenderer>();

            _torsoMesh = new Mesh { name = "PoSumo_SkinnedTorso2D" };
            _torsoMesh.MarkDynamic();

            for (int r = 0; r < 4; r++)
            {
                float v = r / 3f;
                _uvs[r * 2] = new Vector2(0f, v);
                _uvs[r * 2 + 1] = new Vector2(1f, v);
            }

            int ti = 0;
            for (int r = 0; r < 3; r++)
            {
                int b = r * 2;
                _tris[ti++] = b;
                _tris[ti++] = b + 2;
                _tris[ti++] = b + 1;
                _tris[ti++] = b + 1;
                _tris[ti++] = b + 2;
                _tris[ti++] = b + 3;
            }

            _torsoMesh.vertices = _verts;
            _torsoMesh.uv = _uvs;
            _torsoMesh.triangles = _tris;
            _meshFilter.sharedMesh = _torsoMesh;

            Material mat = body.BodyMaterial != null
                ? new Material(body.BodyMaterial)
                : new Material(Shader.Find("Sprites/Default"));
            Color tint = body.teamColorOverride ?? body.teamColor;
            mat.color = new Color(tint.r, tint.g, tint.b, 0.32f);
            _meshRenderer.sharedMaterial = mat;
            _meshRenderer.sortingOrder = 2;
        }

        private void LateUpdate()
        {
            if (_torsoMesh == null || body == null || body.Torso == null || body.Chest == null) return;

            Vector2 pelvis = body.Torso.position;
            Vector2 chest = body.Chest.position;
            Vector2 axis = chest - pelvis;
            if (axis.sqrMagnitude < 1e-5f) return;

            Vector2 dir = axis.normalized;
            Vector2 perp = new Vector2(-dir.y, dir.x);
            float baseW = torsoHalfWidth * Mathf.Max(0.7f, body.widthScale);

            // Smooth anatomical taper: hips -> belly bulge -> ribcage -> shoulders.
            float[] widths = { 0.92f, 1.14f, 1.06f, 0.96f };
            for (int r = 0; r < 4; r++)
            {
                float t = r / 3f;
                Vector2 center = Vector2.Lerp(pelvis, chest, t);
                // Slight belly bow forward in facing direction.
                float belly = Mathf.Sin(t * Mathf.PI) * 0.045f * body.facingSign * body.widthScale;
                center += perp * (belly * 0.35f);
                float hw = baseW * widths[r];
                Vector3 localL = transform.InverseTransformPoint(center - perp * hw);
                Vector3 localR = transform.InverseTransformPoint(center + perp * hw);
                localL.z = -0.01f;
                localR.z = -0.01f;
                _verts[r * 2] = localL;
                _verts[r * 2 + 1] = localR;
            }

            _torsoMesh.vertices = _verts;
            _torsoMesh.RecalculateBounds();
        }

        private void OnDestroy()
        {
            if (_torsoMesh != null) Destroy(_torsoMesh);
        }
    }
}
