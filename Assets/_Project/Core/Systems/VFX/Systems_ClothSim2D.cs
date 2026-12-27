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

        public sealed class ClothApronMesh
        {
            public readonly int Cols = 4;
            public readonly int Rows = 5;
            public readonly Vector2[] Pos;
            public readonly Vector2[] PrevPos;
            public readonly Vector3[] Verts;
            public readonly Mesh Mesh;
            public readonly MeshRenderer Renderer;
            public readonly Transform Anchor;
            public readonly Agent_BipedBody OwnerBody;
            public readonly float ColSpacing;
            public readonly float RowSpacing;

            public ClothApronMesh(string name, Transform parent, Transform anchor, Agent_BipedBody owner, Material mat, Color color, int sortingOrder)
            {
                Anchor = anchor;
                OwnerBody = owner;
                ColSpacing = 0.068f * (owner != null ? Mathf.Clamp(owner.widthScale, 0.8f, 1.35f) : 1f);
                RowSpacing = 0.068f;
                int count = Cols * Rows;
                Pos = new Vector2[count];
                PrevPos = new Vector2[count];
                Verts = new Vector3[count];
                var uvs = new Vector2[count];
                var tris = new int[(Cols - 1) * (Rows - 1) * 6];

                Vector2 origin = anchor != null ? (Vector2)anchor.position : Vector2.zero;
                for (int r = 0; r < Rows; r++)
                {
                    for (int c = 0; c < Cols; c++)
                    {
                        int idx = r * Cols + c;
                        float ox = (c - (Cols - 1) * 0.5f) * ColSpacing;
                        float oy = -r * RowSpacing - 0.04f;
                        Pos[idx] = origin + new Vector2(ox, oy);
                        PrevPos[idx] = Pos[idx];
                        uvs[idx] = new Vector2(c / (float)(Cols - 1), r / (float)(Rows - 1));
                    }
                }

                int ti = 0;
                for (int r = 0; r < Rows - 1; r++)
                {
                    for (int c = 0; c < Cols - 1; c++)
                    {
                        int a = r * Cols + c;
                        int b = a + 1;
                        int d = a + Cols;
                        int e = d + 1;
                        tris[ti++] = a;
                        tris[ti++] = d;
                        tris[ti++] = b;
                        tris[ti++] = b;
                        tris[ti++] = d;
                        tris[ti++] = e;
                    }
                }

                var go = new GameObject(name);
                go.transform.SetParent(parent, false);
                var mf = go.AddComponent<MeshFilter>();
                Renderer = go.AddComponent<MeshRenderer>();
                Mesh = new Mesh { name = $"PoSumo_{name}" };
                Mesh.MarkDynamic();
                Mesh.vertices = Verts;
                Mesh.uv = uvs;
                Mesh.triangles = tris;
                mf.sharedMesh = Mesh;

                var apronMat = new Material(mat) { color = color };
                Renderer.sharedMaterial = apronMat;
                Renderer.sortingOrder = sortingOrder;
            }
        }

        private readonly List<ClothStrand> _strands = new List<ClothStrand>();
        private readonly List<ClothApronMesh> _aprons = new List<ClothApronMesh>();
        private Systems_GameMatchManager _manager;
        private Material _clothMat;

        public int StrandCount => _strands.Count;
        public int TriangulatedApronCount => _aprons.Count;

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
            AddApron($"MawashiApron_{fighter.behaviorName}", body.Torso.transform, body,
                new Color(c.r * 0.85f, c.g * 0.85f, c.b * 0.85f, 0.92f), 4);
        }

        public ClothApronMesh AddApron(string goName, Transform anchor, Agent_BipedBody owner, Color color, int sortingOrder)
        {
            if (_clothMat == null)
            {
                Shader sh = Shader.Find("Sprites/Default");
                _clothMat = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default"));
            }
            var apron = new ClothApronMesh(goName, transform, anchor, owner, _clothMat, color, sortingOrder);
            _aprons.Add(apron);
            return apron;
        }

        public void StepAprons(float dt, float time)
        {
            float clampedDt = Mathf.Clamp(dt, 0.001f, 0.033f);
            float dtSq = clampedDt * clampedDt;

            for (int a = 0; a < _aprons.Count; a++)
            {
                ClothApronMesh apron = _aprons[a];
                Vector2 rootCenter = apron.Anchor != null ? (Vector2)apron.Anchor.position : Vector2.zero;
                Vector2 wind = new Vector2(Mathf.Sin(time * 2.1f + a * 1.3f) * 0.95f, 0f);

                for (int r = 0; r < apron.Rows; r++)
                {
                    for (int c = 0; c < apron.Cols; c++)
                    {
                        int idx = r * apron.Cols + c;
                        if (r == 0)
                        {
                            float ox = (c - (apron.Cols - 1) * 0.5f) * apron.ColSpacing;
                            apron.Pos[idx] = rootCenter + new Vector2(ox, -0.05f);
                            apron.PrevPos[idx] = apron.Pos[idx];
                            continue;
                        }
                        Vector2 curr = apron.Pos[idx];
                        Vector2 vel = (curr - apron.PrevPos[idx]) * damping;
                        apron.PrevPos[idx] = curr;
                        apron.Pos[idx] = curr + vel + (gravity + wind) * dtSq;
                    }
                }

                for (int iter = 0; iter < constraintIterations; iter++)
                {
                    for (int r = 0; r < apron.Rows; r++)
                    {
                        for (int c = 0; c < apron.Cols; c++)
                        {
                            int idx = r * apron.Cols + c;
                            if (c < apron.Cols - 1)
                            {
                                SolveDistance(apron.Pos, idx, idx + 1, apron.ColSpacing, r == 0, r == 0);
                            }
                            if (r < apron.Rows - 1)
                            {
                                SolveDistance(apron.Pos, idx, idx + apron.Cols, apron.RowSpacing, r == 0, false);
                            }
                        }
                    }
                }

                for (int i = 0; i < apron.Pos.Length; i++)
                {
                    Vector3 lp = transform.InverseTransformPoint(apron.Pos[i]);
                    lp.z = -0.014f;
                    apron.Verts[i] = lp;
                }
                apron.Mesh.vertices = apron.Verts;
                apron.Mesh.RecalculateBounds();
            }
        }

        private static void SolveDistance(Vector2[] pos, int i, int j, float restLen, bool pinI, bool pinJ)
        {
            Vector2 delta = pos[j] - pos[i];
            float dist = delta.magnitude;
            if (dist < 1e-5f) return;
            float diff = (dist - restLen) / dist;
            if (pinI && pinJ) return;
            if (pinI) pos[j] -= delta * diff;
            else if (pinJ) pos[i] += delta * diff;
            else
            {
                pos[i] += delta * (0.5f * diff);
                pos[j] -= delta * (0.5f * diff);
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

        private void LateUpdate()
        {
            StepCloth(Time.deltaTime, Time.time);
            StepAprons(Time.deltaTime, Time.time);
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _aprons.Count; i++)
            {
                if (_aprons[i].Mesh != null) Destroy(_aprons[i].Mesh);
                if (_aprons[i].Renderer != null && _aprons[i].Renderer.sharedMaterial != null)
                    Destroy(_aprons[i].Renderer.sharedMaterial);
            }
            _aprons.Clear();
            if (_clothMat != null) Destroy(_clothMat);
        }
    }
}
