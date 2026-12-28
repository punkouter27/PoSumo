using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    /// Seed-driven Procedural Content Generation (PCG) for PoSumo venues (item #18).
    /// Generates distinct sumo hall dressing per bout/tournament round using analytical
    /// quadratic Bezier curves (no Unity.Splines package dependency).
    public sealed class Systems_ProceduralVenue : MonoBehaviour
    {
        public enum VenueTheme
        {
            GrandKokugikan = 0,
            LanternNightShrine = 1,
            AutumnCourtyard = 2,
            StormOpenAir = 3,
        }

        public readonly struct VenuePalette
        {
            public readonly string Title;
            public readonly Color RoofAccent;
            public readonly Color BannerPrimary;
            public readonly Color BannerSecondary;
            public readonly Color HazeTint;
            public readonly Color LanternTint;

            public VenuePalette(string title, Color roof, Color bannerA, Color bannerB, Color haze, Color lantern)
            {
                Title = title;
                RoofAccent = roof;
                BannerPrimary = bannerA;
                BannerSecondary = bannerB;
                HazeTint = haze;
                LanternTint = lantern;
            }
        }

        public int venueSeed = 0;
        public VenueTheme ActiveTheme { get; private set; }
        public VenuePalette ActivePalette { get; private set; }

        private readonly List<GameObject> _generated = new List<GameObject>();
        private Material _mat;

        private void Start()
        {
            int seed = venueSeed != 0 ? venueSeed : ComputeDefaultSeed();
            BuildVenue(seed);
        }

        public static VenuePalette PaletteFor(VenueTheme theme)
        {
            switch (theme)
            {
                case VenueTheme.LanternNightShrine:
                    return new VenuePalette(
                        "Lantern Night Shrine",
                        new Color(0.16f, 0.14f, 0.24f),
                        new Color(0.76f, 0.18f, 0.18f),
                        new Color(0.95f, 0.72f, 0.26f),
                        new Color(0.18f, 0.22f, 0.36f),
                        new Color(1f, 0.56f, 0.22f));
                case VenueTheme.AutumnCourtyard:
                    return new VenuePalette(
                        "Autumn Shrine Courtyard",
                        new Color(0.32f, 0.20f, 0.14f),
                        new Color(0.84f, 0.42f, 0.14f),
                        new Color(0.94f, 0.80f, 0.44f),
                        new Color(0.55f, 0.38f, 0.28f),
                        new Color(1f, 0.74f, 0.35f));
                case VenueTheme.StormOpenAir:
                    return new VenuePalette(
                        "Stormy Open-Air Dohyo",
                        new Color(0.14f, 0.19f, 0.25f),
                        new Color(0.24f, 0.42f, 0.68f),
                        new Color(0.84f, 0.88f, 0.94f),
                        new Color(0.28f, 0.36f, 0.48f),
                        new Color(0.75f, 0.88f, 1f));
                default:
                    return new VenuePalette(
                        "Grand Kokugikan",
                        new Color(0.22f, 0.18f, 0.15f),
                        new Color(0.52f, 0.16f, 0.44f),
                        new Color(0.92f, 0.78f, 0.34f),
                        new Color(0.42f, 0.44f, 0.55f),
                        new Color(1f, 0.64f, 0.30f));
            }
        }

        /// Builds procedural spline garlands and flanking banners deterministically from `seed`.
        public void BuildVenue(int seed)
        {
            ClearGenerated();
            ActiveTheme = (VenueTheme)(Mathf.Abs(seed) % 4);
            ActivePalette = PaletteFor(ActiveTheme);

            if (_mat == null)
            {
                Material sharedLit = Systems_ArenaLighting.LitSpriteMaterial();
                if (sharedLit != null)
                {
                    _mat = new Material(sharedLit);
                }
                else
                {
                    Shader sh = Shader.Find("Sprites/Default");
                    _mat = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default"));
                }
            }

            Systems_GameMatchManager mgr = FindAnyObjectByType<Systems_GameMatchManager>();
            Vector3 home = mgr != null ? mgr.transform.position : transform.position;

            // 1) Spline-driven ceremonial rope garland draped across the upper hall.
            BuildSplineGarland(home, seed);

            // 2) Seeded ceremonial nobori banners flanking the far backdrop (behind crowd layer).
            var rng = new System.Random(seed ^ 0x51A3);
            int bannerPairs = 3;
            for (int i = 0; i < bannerPairs; i++)
            {
                float xOff = 4.9f + i * 1.15f + (float)(rng.NextDouble() * 0.25 - 0.125);
                float h = 1.6f + (float)(rng.NextDouble() * 0.6);
                Color col = (i % 2 == 0) ? ActivePalette.BannerPrimary : ActivePalette.BannerSecondary;
                SpawnBanner($"Nobori_L_{i}", home + new Vector3(-xOff, 2.3f, 0f), 0.36f, h, col);
                SpawnBanner($"Nobori_R_{i}", home + new Vector3(xOff, 2.3f, 0f), 0.36f, h, col);
            }

            // 3) Gently harmonize atmosphere haze and lantern hues with the generated venue.
            Systems_ArenaAtmosphere atm = FindAnyObjectByType<Systems_ArenaAtmosphere>();
            if (atm != null) atm.hazeColor = ActivePalette.HazeTint;

            Systems_ArenaLanterns lanterns = FindAnyObjectByType<Systems_ArenaLanterns>();
            if (lanterns != null) lanterns.lanternColor = ActivePalette.LanternTint;
        }

        private void BuildSplineGarland(Vector3 home, int seed)
        {
            float sag = 0.55f + (Mathf.Abs(seed) % 3) * 0.15f;
            Vector3 p0 = new Vector3(home.x - 5.4f, home.y + 4.8f, 0f);
            Vector3 p1 = new Vector3(home.x, home.y + 4.8f - sag, 0f);
            Vector3 p2 = new Vector3(home.x + 5.4f, home.y + 4.8f, 0f);

            var go = new GameObject("PCG_SplineGarland");
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            const int samples = 24;
            lr.positionCount = samples;
            lr.startWidth = 0.06f;
            lr.endWidth = 0.06f;
            lr.useWorldSpace = true;
            lr.sharedMaterial = _mat;
            lr.startColor = ActivePalette.BannerSecondary;
            lr.endColor = ActivePalette.BannerPrimary;
            lr.sortingOrder = -3;

            for (int i = 0; i < samples; i++)
            {
                float t = i / (float)(samples - 1);
                float u = 1f - t;
                Vector3 pos = u * u * p0 + 2f * u * t * p1 + t * t * p2;
                lr.SetPosition(i, pos);
            }
            _generated.Add(go);
        }

        private static Mesh s_unitQuadMesh;

        /// Shared procedural 1x1 quad mesh (no 3D MeshCollider), avoiding stripped-class
        /// WebGL console errors from GameObject.CreatePrimitive(PrimitiveType.Quad).
        public static Mesh SharedUnitQuadMesh()
        {
            if (s_unitQuadMesh == null)
            {
                s_unitQuadMesh = new Mesh { name = "PoSumo_UnitQuad" };
                s_unitQuadMesh.vertices = new[]
                {
                    new Vector3(-0.5f, -0.5f, 0f),
                    new Vector3( 0.5f, -0.5f, 0f),
                    new Vector3(-0.5f,  0.5f, 0f),
                    new Vector3( 0.5f,  0.5f, 0f),
                };
                s_unitQuadMesh.normals = new[]
                {
                    Vector3.back, Vector3.back, Vector3.back, Vector3.back,
                };
                s_unitQuadMesh.uv = new[]
                {
                    new Vector2(0f, 0f),
                    new Vector2(1f, 0f),
                    new Vector2(0f, 1f),
                    new Vector2(1f, 1f),
                };
                s_unitQuadMesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
                s_unitQuadMesh.RecalculateBounds();
            }
            return s_unitQuadMesh;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetQuadMeshStatic() => s_unitQuadMesh = null;

        private static GameObject CreateQuadObject(string goName, out MeshRenderer mr)
        {
            var go = new GameObject(goName);
            go.AddComponent<MeshFilter>().sharedMesh = SharedUnitQuadMesh();
            mr = go.AddComponent<MeshRenderer>();
            return go;
        }

        private void SpawnBanner(string goName, Vector3 pos, float width, float height, Color color)
        {
            // Uniformly-scaled root so child kamon diamond is never sheared by non-uniform parent scale.
            var root = new GameObject(goName);
            root.transform.SetParent(transform, false);
            root.transform.position = pos;

            var body = CreateQuadObject("Cloth", out MeshRenderer mr);
            body.transform.SetParent(root.transform, false);
            body.transform.localScale = new Vector3(width, height, 1f);
            var mat = new Material(_mat);
            // Muted silk tone so banners sit behind the wrestlers instead of triggering bloom.
            mat.color = new Color(color.r * 0.58f, color.g * 0.58f, color.b * 0.58f, 0.88f);
            mr.sharedMaterial = mat;
            mr.sortingOrder = -8;

            var border = CreateQuadObject("Trim", out MeshRenderer bmr);
            border.transform.SetParent(root.transform, false);
            border.transform.localPosition = new Vector3(0f, 0f, 0.01f);
            border.transform.localScale = new Vector3(width + 0.05f, height + 0.05f, 1f);
            var trimCol = ActivePalette.BannerSecondary;
            var bmat = new Material(_mat) { color = new Color(trimCol.r * 0.48f, trimCol.g * 0.48f, trimCol.b * 0.48f, 0.85f) };
            bmr.sharedMaterial = bmat;
            bmr.sortingOrder = -9;

            var crest = CreateQuadObject("Kamon", out MeshRenderer cmr);
            crest.transform.SetParent(root.transform, false);
            crest.transform.localPosition = new Vector3(0f, height * 0.18f, -0.01f);
            crest.transform.localRotation = Quaternion.Euler(0f, 0f, 45f);
            float crestSize = width * 0.42f;
            crest.transform.localScale = new Vector3(crestSize, crestSize, 1f);
            var cmat = new Material(_mat) { color = new Color(0.68f, 0.62f, 0.46f, 0.88f) };
            cmr.sharedMaterial = cmat;
            cmr.sortingOrder = -7;

            _generated.Add(root);
        }

        private static int ComputeDefaultSeed()
        {
            // Vary deterministically across tournament progression when no explicit seed is set.
            int matchSeed = System.DateTime.UtcNow.DayOfYear * 31 + Time.frameCount;
            return matchSeed;
        }

        private void ClearGenerated()
        {
            for (int i = 0; i < _generated.Count; i++)
            {
                if (_generated[i] != null) Destroy(_generated[i]);
            }
            _generated.Clear();
        }

        private void OnDestroy()
        {
            ClearGenerated();
            if (_mat != null) Destroy(_mat);
        }
    }
}
