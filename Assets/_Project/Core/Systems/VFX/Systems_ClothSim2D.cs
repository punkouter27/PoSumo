using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// 2D Verlet/XPBD cloth & tassel physics simulator (item #9 — Cloth).
    /// Simulates hanging mawashi sagari (apron tassels) anchored to each fighter's pelvis plus
    /// four traditional colored silk tsuriyane corner tassels (green, red, white, black) swaying
    /// in airflow and reacting to `Sensor_Impact` shockwaves. Strictly visual; brain-safe.
    public sealed class Systems_ClothSim2D : MonoBehaviour
    {
        public sealed class ClothStrand
        {
            public readonly Vector2[] Pos;
            public readonly Vector2[] PrevPos;
            public readonly float SegmentLength;
            public readonly LineRenderer Renderer;
            public Transform Anchor;
            public Vector2 AnchorOffset;
            public Agent_BipedBody OwnerBody;

            public ClothStrand(int nodes, float segmentLength, LineRenderer renderer, Transform anchor, Vector2 offset, Agent_BipedBody ownerBody = null)
            {
                Pos = new Vector2[nodes];
                PrevPos = new Vector2[nodes];
                SegmentLength = segmentLength;
                Renderer = renderer;
                Anchor = anchor;
                AnchorOffset = offset;
                OwnerBody = ownerBody;

                Vector2 root = anchor != null ? (Vector2)anchor.position + offset : offset;
                for (int i = 0; i < nodes; i++)
                {
                    Vector2 p = root + Vector2.down * (i * segmentLength);
                    Pos[i] = p;
                    PrevPos[i] = p;
                }
            }
        }

        public Vector2 gravity = new Vector2(0f, -9.81f);
        [Range(0.90f, 0.999f)] public float damping = 0.975f;
        public int constraintIterations = 5;

        private readonly List<ClothStrand> _strands = new List<ClothStrand>();
        private Systems_GameMatchManager _manager;
        private Material _clothMat;

        public int StrandCount => _strands.Count;

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable() => Sensor_Impact.AnyImpact -= OnImpact;

        private void Start()
        {
            Material sharedLit = Systems_ArenaLighting.LitSpriteMaterial();
            if (sharedLit != null)
            {
                _clothMat = new Material(sharedLit);
            }
            else
            {
                Shader sh = Shader.Find("Sprites/Default");
                _clothMat = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default"));
            }
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();

            if (_manager != null)
            {
                AttachMawashiTassels(_manager.wrestlerA);
                AttachMawashiTassels(_manager.wrestlerB);
                SpawnTsuriyaneTassels(_manager.transform.position);
            }
        }

        private void AttachMawashiTassels(Agent_Biped fighter)
        {
            if (fighter == null) return;
            Agent_BipedBody body = fighter.GetComponent<Agent_BipedBody>();
            if (body == null || body.Torso == null) return;

            Color c = Color.Lerp(body.teamColorOverride ?? body.teamColor, Color.white, 0.25f);
            for (int i = -1; i <= 1; i++)
            {
                Vector2 offset = new Vector2(i * 0.065f, -0.08f);
                AddStrand($"Sagari_{fighter.behaviorName}_{i + 1}", 5, 0.065f, 0.036f, c, body.Torso.transform, offset, 7, body);
            }
        }

        private void SpawnTsuriyaneTassels(Vector3 home)
        {
            Color[] colors =
            {
                new Color(0.18f, 0.62f, 0.34f, 0.9f), // East green
                new Color(0.84f, 0.22f, 0.20f, 0.9f), // South red
                new Color(0.93f, 0.92f, 0.88f, 0.9f), // West white
                new Color(0.18f, 0.19f, 0.24f, 0.9f), // North black
            };
            float[] xs = { -4.4f, -2.2f, 2.2f, 4.4f };
            for (int i = 0; i < 4; i++)
            {
                AddStrand($"RoofTassel_{i}", 6, 0.14f, 0.075f, colors[i], null, new Vector2(home.x + xs[i], home.y + 4.35f), -2);
            }
        }

        public ClothStrand AddStrand(string goName, int nodes, float segLen, float width, Color color, Transform anchor, Vector2 offset, int sortingOrder, Agent_BipedBody ownerBody = null)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = nodes;
            lr.startWidth = width;
            lr.endWidth = width * 0.58f;
            lr.useWorldSpace = true;
            lr.numCapVertices = 3;
            lr.numCornerVertices = 2;
            lr.sharedMaterial = _clothMat;
            lr.startColor = color;
            lr.endColor = new Color(color.r * 0.72f, color.g * 0.72f, color.b * 0.72f, color.a);
            lr.sortingOrder = sortingOrder;

            var strand = new ClothStrand(nodes, segLen, lr, anchor, offset, ownerBody);
            _strands.Add(strand);
            return strand;
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 4.5f) return;

            Vector2 origin = collision.GetContact(0).point;
            float strength = Mathf.InverseLerp(4.5f, 11f, speed) * 0.12f;
            ApplyRadialGust(origin, 2.5f, strength);
        }

        public void ApplyRadialGust(Vector2 origin, float radius, float impulse)
        {
            float rSq = radius * radius;
            for (int s = 0; s < _strands.Count; s++)
            {
                ClothStrand strand = _strands[s];
                for (int i = 1; i < strand.Pos.Length; i++)
                {
                    Vector2 d = strand.Pos[i] - origin;
                    float distSq = d.sqrMagnitude;
                    if (distSq > 1e-4f && distSq < rSq)
                    {
                        float falloff = 1f - Mathf.Sqrt(distSq) / radius;
                        strand.Pos[i] += d.normalized * (impulse * falloff);
                    }
                }
            }
        }

        public void StepCloth(float dt, float time)
        {
            float clampedDt = Mathf.Clamp(dt, 0.001f, 0.033f);
            float dtSq = clampedDt * clampedDt;

            for (int s = 0; s < _strands.Count; s++)
            {
                ClothStrand strand = _strands[s];
                int n = strand.Pos.Length;
                Vector2 wind = new Vector2(Mathf.Sin(time * 1.9f + s * 1.1f) * 1.25f, 0f);
                Vector2 root = strand.Anchor != null
                    ? (Vector2)strand.Anchor.TransformPoint(strand.AnchorOffset)
                    : strand.AnchorOffset;

                strand.Pos[0] = root;
                strand.PrevPos[0] = root;

                for (int i = 1; i < n; i++)
                {
                    Vector2 curr = strand.Pos[i];
                    Vector2 vel = (curr - strand.PrevPos[i]) * damping;
                    strand.PrevPos[i] = curr;
                    strand.Pos[i] = curr + vel + (gravity + wind) * dtSq;
                }

                for (int iter = 0; iter < constraintIterations; iter++)
                {
                    strand.Pos[0] = root;
                    for (int i = 0; i < n - 1; i++)
                    {
                        Vector2 delta = strand.Pos[i + 1] - strand.Pos[i];
                        float dist = delta.magnitude;
                        if (dist < 1e-5f) continue;
                        float diff = (dist - strand.SegmentLength) / dist;
                        if (i == 0)
                        {
                            strand.Pos[i + 1] -= delta * diff;
                        }
                        else
                        {
                            strand.Pos[i] += delta * (0.5f * diff);
                            strand.Pos[i + 1] -= delta * (0.5f * diff);
                        }
                    }
                    // Body-capsule push-out so mawashi sagari drape over thighs instead of clipping.
                    if (strand.OwnerBody != null && strand.OwnerBody.Parts != null)
                    {
                        PushOutsideBody(strand, strand.OwnerBody);
                    }
                }

                if (strand.Renderer != null)
                {
                    for (int i = 0; i < n; i++)
                    {
                        strand.Renderer.SetPosition(i, new Vector3(strand.Pos[i].x, strand.Pos[i].y, -0.02f));
                    }
                }
            }
        }

        private static void PushOutsideBody(ClothStrand strand, Agent_BipedBody body)
        {
            int[] parts = { 1, 4 }; // near & far thighs
            for (int pIdx = 0; pIdx < parts.Length; pIdx++)
            {
                int part = parts[pIdx];
                if (part >= body.Parts.Length || body.Parts[part] == null) continue;
                Rigidbody2D rb = body.Parts[part];
                Vector2 center = rb.position;
                Vector2 up = rb.transform.up;
                Vector2 a = center - up * 0.16f;
                Vector2 b = center + up * 0.16f;
                float radius = 0.085f;
                for (int i = 1; i < strand.Pos.Length; i++)
                {
                    Vector2 ab = b - a;
                    float abSq = ab.sqrMagnitude;
                    float proj = abSq > 1e-5f ? Mathf.Clamp01(Vector2.Dot(strand.Pos[i] - a, ab) / abSq) : 0f;
                    Vector2 closest = a + ab * proj;
                    Vector2 diff = strand.Pos[i] - closest;
                    float dist = diff.magnitude;
                    if (dist < radius && dist > 1e-4f)
                    {
                        strand.Pos[i] = closest + diff * (radius / dist);
                    }
                }
            }
        }

        private void LateUpdate() => StepCloth(Time.deltaTime, Time.time);

        private void OnDestroy()
        {
            if (_clothMat != null) Destroy(_clothMat);
        }
    }
}
