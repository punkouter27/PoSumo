using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// Unified 2D skinned body mesh overlay driven by `Agent_BipedBody`'s 16 rigid segments
    /// (items #1, #2, #5). Bridges the articulated spine, shoulders/elbows, hips/knees, and
    /// neck into continuous lit ribbons fed by `Systems_SoftBodyDeformer` displacements and
    /// per-part clothing/skin vertex colors. Strictly visual: zero collider, mass, or observation changes.
    public sealed class Systems_SkinnedBodyVisual : MonoBehaviour
    {
        private const int TORSO_ROWS = 12;
        private const int LIMB_ROWS = 6;
        private const int NECK_ROWS = 3;

        public Agent_BipedBody body;

        [Tooltip("Half-width multiplier relative to the fighter's widthScale.")]
        public float torsoHalfWidth = 0.175f;

        private sealed class RibbonMesh
        {
            public readonly Mesh Mesh;
            public readonly MeshRenderer Renderer;
            public readonly Vector3[] Verts;
            public readonly Color[] Colors;
            public readonly int Rows;
            public readonly int[] PartIndices;
            public readonly float[] HalfWidths;
            public readonly bool IsLimb;

            public RibbonMesh(string name, int rows, Material mat, int sortingOrder, Transform parent,
                              int[] partIndices, float[] halfWidths, bool isLimb)
            {
                Rows = rows;
                PartIndices = partIndices;
                HalfWidths = halfWidths;
                IsLimb = isLimb;

                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                var mf = go.AddComponent<MeshFilter>();
                Renderer = go.AddComponent<MeshRenderer>();

                Mesh = new Mesh { name = $"PoSumo_{name}" };
                Mesh.MarkDynamic();

                Verts = new Vector3[rows * 2];
                Colors = new Color[rows * 2];
                var uvs = new Vector2[rows * 2];
                var tris = new int[(rows - 1) * 6];

                for (int r = 0; r < rows; r++)
                {
                    float v = r / (float)(rows - 1);
                    uvs[r * 2] = new Vector2(0f, v);
                    uvs[r * 2 + 1] = new Vector2(1f, v);
                }

                int ti = 0;
                for (int r = 0; r < rows - 1; r++)
                {
                    int b = r * 2;
                    tris[ti++] = b;
                    tris[ti++] = b + 2;
                    tris[ti++] = b + 1;
                    tris[ti++] = b + 1;
                    tris[ti++] = b + 2;
                    tris[ti++] = b + 3;
                }

                Mesh.vertices = Verts;
                Mesh.colors = Colors;
                Mesh.uv = uvs;
                Mesh.triangles = tris;
                mf.sharedMesh = Mesh;

                Renderer.sharedMaterial = mat;
                Renderer.sortingOrder = sortingOrder;
            }
        }

        private readonly List<RibbonMesh> _ribbons = new List<RibbonMesh>();
        private RibbonMesh _torso;
        private RibbonMesh _legNear, _legFar;
        private RibbonMesh _armNear, _armFar;
        private RibbonMesh _neck;
        private Systems_SoftBodyDeformer _softBody;
        private Material _sharedMat;
        private bool _built;

        public int ActiveMeshCount => _ribbons.Count;
        public bool HasNeckBridge => _neck != null;

        private void Start() => EnsureBuilt();

        /// Builds all skinned ribbon meshes on demand (safe to call from EditMode tests).
        public void EnsureBuilt()
        {
            if (_built) return;
            if (body == null) body = GetComponentInParent<Agent_BipedBody>();
            if (body == null || body.Parts == null || body.Parts.Length < 14 || body.Torso == null || body.Chest == null)
            {
                enabled = false;
                return;
            }

            _built = true;
            _sharedMat = body.BodyMaterial != null
                ? body.BodyMaterial
                : new Material(Shader.Find("Sprites/Default"));

            // Find optional soft-body tissue deformer for this fighter.
            Systems_SoftBodyDeformer[] deformers = FindObjectsByType<Systems_SoftBodyDeformer>();
            for (int i = 0; i < deformers.Length; i++)
            {
                if (deformers[i] != null && deformers[i].body == body)
                {
                    _softBody = deformers[i];
                    break;
                }
            }

            // 12-row anatomical spine/torso bridge (pelvis 0 -> lower 7 -> upper 8 -> chest 9).
            _torso = CreateRibbon("SkinnedTorso", TORSO_ROWS, 0,
                new[] { 0, 7, 8, 9 },
                new[] { 0.90f, 1.06f, 1.04f, 0.96f }, false);

            // Continuous joint-bridging limb meshes (near/far depth ordering matches PART_DEFS).
            _legNear = CreateRibbon("SkinnedLegNear", LIMB_ROWS, 2,
                new[] { 1, 2, 3 }, new[] { 0.074f, 0.058f, 0.044f }, true);
            _legFar = CreateRibbon("SkinnedLegFar", LIMB_ROWS, -2,
                new[] { 4, 5, 6 }, new[] { 0.074f, 0.058f, 0.044f }, true);
            _armNear = CreateRibbon("SkinnedArmNear", LIMB_ROWS, 3,
                new[] { 10, 11 }, new[] { 0.054f, 0.046f }, true);
            _armFar = CreateRibbon("SkinnedArmFar", LIMB_ROWS, -3,
                new[] { 12, 13 }, new[] { 0.054f, 0.046f }, true);

            // Visual neck bridge connecting Chest top to Head base (hidden on decapitation).
            // sortingOrder 0 keeps chest/torso blood decals (sortingOrder 1) cleanly on top.
            _neck = CreateRibbon("SkinnedNeck", NECK_ROWS, 0,
                new[] { 9 }, new[] { 0.078f, 0.072f, 0.068f }, false);

            UpdateAllMeshes();
        }

        private RibbonMesh CreateRibbon(string ribbonName, int rows, int sortingOrder,
                                        int[] parts, float[] widths, bool isLimb)
        {
            var r = new RibbonMesh(ribbonName, rows, _sharedMat, sortingOrder, transform, parts, widths, isLimb);
            _ribbons.Add(r);
            return r;
        }

        private void LateUpdate()
        {
            if (!_built) return;
            UpdateAllMeshes();
        }

        private void UpdateAllMeshes()
        {
            if (body == null || body.Parts == null) return;
            UpdateTorso();
            UpdateLimb(_legNear);
            UpdateLimb(_legFar);
            UpdateLimb(_armNear);
            UpdateLimb(_armFar);
            UpdateNeck();
        }

        private void UpdateTorso()
        {
            if (_torso == null || body.Parts.Length < 10) return;
            Vector2 p0 = body.Parts[0].position;
            Vector2 p1 = body.Parts[7].position;
            Vector2 p2 = body.Parts[8].position;
            Vector2 p3 = body.Parts[9].position;

            float baseW = torsoHalfWidth * Mathf.Max(0.7f, body.widthScale);
            for (int r = 0; r < TORSO_ROWS; r++)
            {
                float t = r / (float)(TORSO_ROWS - 1);
                Vector2 center = SampleSpline4(p0, p1, p2, p3, t);
                Vector2 next = SampleSpline4(p0, p1, p2, p3, Mathf.Min(1f, t + 0.05f));
                Vector2 prev = SampleSpline4(p0, p1, p2, p3, Mathf.Max(0f, t - 0.05f));
                Vector2 tangent = (next - prev).sqrMagnitude > 1e-6f ? (next - prev).normalized : Vector2.up;
                Vector2 perp = new Vector2(-tangent.y, tangent.x);

                // Smooth sumo belly/ribcage profile.
                float belly = Mathf.Sin(t * Mathf.PI) * 0.05f * body.widthScale;
                float widthProfile = Mathf.Lerp(0.92f, 1.04f, t) + belly;
                float hw = baseW * widthProfile;

                Vector2 dispL = _softBody != null ? _softBody.SampleDisplacement(t, -1f) : Vector2.zero;
                Vector2 dispR = _softBody != null ? _softBody.SampleDisplacement(t, 1f) : Vector2.zero;

                Vector3 localL = transform.InverseTransformPoint(center - perp * hw + dispL);
                Vector3 localR = transform.InverseTransformPoint(center + perp * hw + dispR);
                localL.z = -0.008f;
                localR.z = -0.008f;
                _torso.Verts[r * 2] = localL;
                _torso.Verts[r * 2 + 1] = localR;

                Color c = SampleSegmentColor(_torso.PartIndices, t);
                c.a = 0.78f;
                _torso.Colors[r * 2] = c;
                _torso.Colors[r * 2 + 1] = c;
            }

            _torso.Mesh.vertices = _torso.Verts;
            _torso.Mesh.colors = _torso.Colors;
            _torso.Mesh.RecalculateBounds();
        }

        private void UpdateLimb(RibbonMesh ribbon)
        {
            if (ribbon == null) return;
            int[] idx = ribbon.PartIndices;
            bool attached = true;
            for (int i = 0; i < idx.Length; i++)
            {
                if (idx[i] >= body.Parts.Length || body.Parts[idx[i]] == null || !body.IsPartAttached(idx[i]))
                {
                    attached = false;
                    break;
                }
            }
            ribbon.Renderer.enabled = attached;
            if (!attached) return;

            for (int r = 0; r < ribbon.Rows; r++)
            {
                float t = r / (float)(ribbon.Rows - 1);
                Vector2 center;
                if (idx.Length == 3)
                {
                    center = SampleQuadBezier(body.Parts[idx[0]].position,
                                              body.Parts[idx[1]].position,
                                              body.Parts[idx[2]].position, t);
                }
                else
                {
                    Vector2 a = body.Parts[idx[0]].position;
                    Vector2 b = body.Parts[idx[1]].position;
                    center = Vector2.Lerp(a, b, t);
                }

                Vector2 dir = r < ribbon.Rows - 1
                    ? (GetLimbPoint(idx, (r + 1) / (float)(ribbon.Rows - 1)) - center)
                    : (center - GetLimbPoint(idx, (r - 1) / (float)(ribbon.Rows - 1)));
                Vector2 tangent = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector2.down;
                Vector2 perp = new Vector2(-tangent.y, tangent.x);

                float hw = SampleWidth(ribbon.HalfWidths, t);
                // Slight anatomical fist/foot cap widening at distal tip.
                if (r == ribbon.Rows - 1) hw *= idx.Length == 2 ? 1.15f : 1.05f;

                Vector3 localL = transform.InverseTransformPoint(center - perp * hw);
                Vector3 localR = transform.InverseTransformPoint(center + perp * hw);
                localL.z = -0.004f;
                localR.z = -0.004f;
                ribbon.Verts[r * 2] = localL;
                ribbon.Verts[r * 2 + 1] = localR;

                Color c = SampleSegmentColor(idx, t);
                c.a = 0.78f;
                ribbon.Colors[r * 2] = c;
                ribbon.Colors[r * 2 + 1] = c;
            }

            ribbon.Mesh.vertices = ribbon.Verts;
            ribbon.Mesh.colors = ribbon.Colors;
            ribbon.Mesh.RecalculateBounds();
        }

        private void UpdateNeck()
        {
            if (_neck == null) return;
            bool show = body.Chest != null && body.HeadRenderer != null && !body.HeadDetached;
            _neck.Renderer.enabled = show;
            if (!show) return;

            Vector2 chestTop = body.Chest.position + (Vector2)(body.Chest.transform.up * 0.08f);
            Vector2 headBase = body.HeadRenderer.transform.position;
            Vector2 axis = headBase - chestTop;
            Vector2 tangent = axis.sqrMagnitude > 1e-6f ? axis.normalized : Vector2.up;
            Vector2 perp = new Vector2(-tangent.y, tangent.x);

            Color skin = body.teamColorOverride ?? body.teamColor;
            skin = Color.Lerp(skin, new Color(0.88f, 0.72f, 0.60f, 1f), 0.35f);
            skin.a = 0.96f;

            for (int r = 0; r < NECK_ROWS; r++)
            {
                float t = r / (float)(NECK_ROWS - 1);
                Vector2 center = Vector2.Lerp(chestTop, headBase, t);
                float hw = _neck.HalfWidths[r] * Mathf.Clamp(body.widthScale, 0.85f, 1.25f);
                Vector3 localL = transform.InverseTransformPoint(center - perp * hw);
                Vector3 localR = transform.InverseTransformPoint(center + perp * hw);
                localL.z = -0.005f;
                localR.z = -0.005f;
                _neck.Verts[r * 2] = localL;
                _neck.Verts[r * 2 + 1] = localR;
                _neck.Colors[r * 2] = skin;
                _neck.Colors[r * 2 + 1] = skin;
            }

            _neck.Mesh.vertices = _neck.Verts;
            _neck.Mesh.colors = _neck.Colors;
            _neck.Mesh.RecalculateBounds();
        }

        private Vector2 GetLimbPoint(int[] idx, float t)
        {
            if (idx.Length == 3)
            {
                return SampleQuadBezier(body.Parts[idx[0]].position,
                                        body.Parts[idx[1]].position,
                                        body.Parts[idx[2]].position, t);
            }
            return Vector2.Lerp(body.Parts[idx[0]].position, body.Parts[idx[1]].position, t);
        }

        private Color SampleSegmentColor(int[] indices, float t)
        {
            float scaled = t * (indices.Length - 1);
            int i0 = Mathf.Clamp(Mathf.FloorToInt(scaled), 0, indices.Length - 1);
            int i1 = Mathf.Clamp(i0 + 1, 0, indices.Length - 1);
            return Color.Lerp(body.PartBaseColor(indices[i0]), body.PartBaseColor(indices[i1]), scaled - i0);
        }

        private static float SampleWidth(float[] widths, float t)
        {
            float scaled = t * (widths.Length - 1);
            int i0 = Mathf.Clamp(Mathf.FloorToInt(scaled), 0, widths.Length - 1);
            int i1 = Mathf.Clamp(i0 + 1, 0, widths.Length - 1);
            return Mathf.Lerp(widths[i0], widths[i1], scaled - i0);
        }

        private static Vector2 SampleQuadBezier(Vector2 a, Vector2 b, Vector2 c, float t)
        {
            float u = 1f - t;
            return u * u * a + 2f * u * t * b + t * t * c;
        }

        private static Vector2 SampleSpline4(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
        {
            float u = 1f - t;
            return u * u * u * p0 + 3f * u * u * t * p1 + 3f * u * t * t * p2 + t * t * t * p3;
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _ribbons.Count; i++)
            {
                if (_ribbons[i].Mesh != null) Destroy(_ribbons[i].Mesh);
            }
            _ribbons.Clear();
            // Only destroy fallback unlit material; body.BodyMaterial belongs to Agent_BipedBody.
            if (_sharedMat != null && (body == null || _sharedMat != body.BodyMaterial))
            {
                Destroy(_sharedMat);
            }
        }
    }
}
