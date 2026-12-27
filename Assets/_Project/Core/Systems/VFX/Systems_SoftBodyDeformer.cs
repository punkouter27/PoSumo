using Unity.Mathematics;
using UnityEngine;

namespace PoSumo
{
    /// Secondary 2D XPBD soft-body tissue & sumo-belly deformer (item #8 — Softbody).
    /// Simulates a 12-node damped spring-mass elastic ring wrapped around a fighter's torso:
    ///   - Compresses and ripples along the contact normal on `Sensor_Impact.AnyImpact`
    ///   - Bulges radially with joint torque exertion (`JointLoad01`)
    ///   - Feeds live displacements directly into `Systems_SkinnedBodyVisual` via SampleDisplacement()
    /// Strictly visual (zero `Physics2D` bodies or colliders), so no ONNX policy is affected.
    public sealed class Systems_SoftBodyDeformer : MonoBehaviour
    {
        public const int NODE_COUNT = 12;

        public Agent_BipedBody body;

        [Tooltip("Spring stiffness pulling soft-body nodes back toward the rest contour.")]
        public float stiffness = 115f;
        [Tooltip("Velocity damping preventing ringing.")]
        public float damping = 11f;
        [Tooltip("Max radial bulge added at full muscle torque load.")]
        public float torqueBulgeScale = 0.06f;

        private readonly Vector2[] _disp = new Vector2[NODE_COUNT];
        private readonly Vector2[] _vel = new Vector2[NODE_COUNT];
        private readonly Vector3[] _verts = new Vector3[NODE_COUNT + 1];
        private readonly Vector2[] _uvs = new Vector2[NODE_COUNT + 1];
        private readonly int[] _tris = new int[NODE_COUNT * 3];

        private Mesh _mesh;
        private MeshRenderer _renderer;
        private Material _material;
        private bool _drivenBySkinnedBody;
        private static readonly int MuscleStrainId = Shader.PropertyToID("_MuscleStrain");

        public float PeakDisplacement { get; private set; }
        public float TorsoStrain01 { get; private set; }
        public float LimbStrain01 { get; private set; }

        /// Computes area-preserving 2D squash-stretch factors (sx * sy == 1) from strain [0..1].
        public static Vector2 ComputeAreaPreservingScale(float strain01)
        {
            float s = Mathf.Clamp01(strain01);
            float sx = 1f + s * 0.14f;
            float sy = 1f / sx;
            return new Vector2(sx, sy);
        }

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable() => Sensor_Impact.AnyImpact -= OnImpact;

        private void Start()
        {
            if (body == null) body = GetComponentInParent<Agent_BipedBody>();
            if (body == null || body.Torso == null)
            {
                enabled = false;
                return;
            }

            // If a unified lit skinned mesh exists for this fighter, it consumes our
            // live XPBD displacements directly so sweat/rim/normals deform with the tissue.
            Systems_SkinnedBodyVisual[] visuals = FindObjectsByType<Systems_SkinnedBodyVisual>();
            for (int i = 0; i < visuals.Length; i++)
            {
                if (visuals[i] != null && visuals[i].body == body)
                {
                    _drivenBySkinnedBody = true;
                    break;
                }
            }

            var go = new GameObject("SoftBodyBelly");
            go.transform.SetParent(transform, false);
            var mf = go.AddComponent<MeshFilter>();
            _renderer = go.AddComponent<MeshRenderer>();

            _mesh = new Mesh { name = "PoSumo_SoftBody2D" };
            _mesh.MarkDynamic();

            _uvs[0] = new Vector2(0.5f, 0.5f);
            for (int i = 0; i < NODE_COUNT; i++)
            {
                float ang = i * (2f * Mathf.PI / NODE_COUNT);
                _uvs[i + 1] = new Vector2(0.5f + 0.5f * Mathf.Cos(ang), 0.5f + 0.5f * Mathf.Sin(ang));
                int next = (i + 1) % NODE_COUNT;
                _tris[i * 3] = 0;
                _tris[i * 3 + 1] = i + 1;
                _tris[i * 3 + 2] = next + 1;
            }
            _mesh.vertices = _verts;
            _mesh.uv = _uvs;
            _mesh.triangles = _tris;
            mf.sharedMesh = _mesh;

            if (body.BodyMaterial != null)
            {
                _material = new Material(body.BodyMaterial);
            }
            else
            {
                Shader sh = Shader.Find("Sprites/Default");
                _material = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default"));
            }
            Color c = body.PartBaseColor(0);
            float alpha = _drivenBySkinnedBody ? 0.14f : 0.42f;
            _material.color = new Color(c.r, c.g, c.b, alpha);
            _renderer.sharedMaterial = _material;
            _renderer.sortingOrder = 1;
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (reporter == null || reporter.owner != body || collision == null || collision.contactCount == 0) return;
            float impulse = Sensor_Impact.NormalImpulse(collision);
            if (impulse < 1.5f) return;

            ContactPoint2D contact = collision.GetContact(0);
            ApplyImpactImpulse(contact.point, contact.normal, Mathf.Clamp(impulse * 0.14f, 0.08f, 1.4f));
        }

        /// Applies a localized indentation impulse to the soft-body spring ring (also testable directly).
        public void ApplyImpactImpulse(Vector2 worldPoint, Vector2 normal, float strength)
        {
            if (body == null || body.Torso == null) return;
            Vector2 center = body.Torso.position;
            Vector2 dir = (worldPoint - center).sqrMagnitude > 1e-6f
                ? (worldPoint - center).normalized
                : (normal.sqrMagnitude > 1e-6f ? -normal.normalized : Vector2.right);

            for (int i = 0; i < NODE_COUNT; i++)
            {
                float ang = i * (2f * Mathf.PI / NODE_COUNT);
                Vector2 nodeDir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                float align = Mathf.Max(0f, Vector2.Dot(nodeDir, dir));
                // Indent where struck, bulge slightly on perpendicular flanks (volume conservation).
                float perpWave = 1f - align;
                _vel[i] += (-nodeDir * (align * strength * 2.2f)) + (nodeDir * (perpWave * strength * 0.45f));
            }
        }

        /// Samples the interpolated XPBD displacement along a torso height [0..1] and side (-1 left, +1 right).
        public Vector2 SampleDisplacement(float normalizedHeight01, float sideSign)
        {
            float y = Mathf.Lerp(-0.85f, 0.85f, Mathf.Clamp01(normalizedHeight01));
            float x = sideSign >= 0f ? 1f : -1f;
            float angle = Mathf.Atan2(y, x);
            if (angle < 0f) angle += 2f * Mathf.PI;
            float fIdx = angle / (2f * Mathf.PI) * NODE_COUNT;
            int i0 = Mathf.FloorToInt(fIdx) % NODE_COUNT;
            int i1 = (i0 + 1) % NODE_COUNT;
            float frac = fIdx - Mathf.Floor(fIdx);
            return Vector2.Lerp(_disp[i0], _disp[i1], frac);
        }

        /// Steps the 12-node XPBD/spring-mass tissue ring forward by dt seconds.
        public void StepSimulation(float dt, float meanLoad01)
        {
            float clampedDt = Mathf.Clamp(dt, 0.001f, 0.033f);
            float peak = 0f;

            for (int i = 0; i < NODE_COUNT; i++)
            {
                int prev = (i - 1 + NODE_COUNT) % NODE_COUNT;
                int next = (i + 1) % NODE_COUNT;
                Vector2 neighborAvg = 0.5f * (_disp[prev] + _disp[next]);
                Vector2 shear = (neighborAvg - _disp[i]) * (stiffness * 0.45f);
                Vector2 restore = -_disp[i] * stiffness;
                Vector2 acc = restore + shear - _vel[i] * damping;
                _vel[i] += acc * clampedDt;
                _disp[i] += _vel[i] * clampedDt;

                // Soft volume/stretch clamp so extreme hits never invert triangles.
                float mag = _disp[i].magnitude;
                if (mag > 0.14f) _disp[i] *= 0.14f / mag;
                if (mag > peak) peak = mag;
            }

            PeakDisplacement = peak;
            TorsoStrain01 = Mathf.Clamp01(peak / 0.10f * 0.65f + meanLoad01 * 0.55f);
            LimbStrain01 = Mathf.Clamp01(meanLoad01 * 0.85f);
            if (body != null && body.BodyMaterial != null && body.BodyMaterial.HasProperty(MuscleStrainId))
            {
                body.BodyMaterial.SetFloat(MuscleStrainId, TorsoStrain01);
            }

            if (_mesh == null || body == null || body.Torso == null) return;

            Vector2 center = body.Chest != null
                ? Vector2.Lerp(body.Torso.position, body.Chest.position, 0.45f)
                : body.Torso.position;
            Vector2 squash = ComputeAreaPreservingScale(TorsoStrain01);
            float rx = ((0.22f * Mathf.Max(0.75f, body.widthScale)) + meanLoad01 * torqueBulgeScale) * squash.x;
            float ry = 0.34f * squash.y;

            Vector3 localCenter = transform.InverseTransformPoint(center);
            localCenter.z = -0.015f;
            _verts[0] = localCenter;

            for (int i = 0; i < NODE_COUNT; i++)
            {
                float ang = i * (2f * Mathf.PI / NODE_COUNT);
                Vector2 rest = new Vector2(math.cos(ang) * rx, math.sin(ang) * ry);
                Vector3 wp = center + rest + _disp[i];
                Vector3 lp = transform.InverseTransformPoint(wp);
                lp.z = -0.015f;
                _verts[i + 1] = lp;
            }

            _mesh.vertices = _verts;
            _mesh.RecalculateBounds();
        }

        private void LateUpdate()
        {
            if (body == null || body.Torso == null) return;
            float loadSum = 0f;
            int jointCount = body.Joints != null ? body.Joints.Length : 0;
            for (int j = 0; j < jointCount; j++) loadSum += body.JointLoad01(j);
            float meanLoad = jointCount > 0 ? loadSum / jointCount : 0f;
            StepSimulation(Time.deltaTime, meanLoad);
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
            if (_material != null) Destroy(_material);
        }
    }
}
