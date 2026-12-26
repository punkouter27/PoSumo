using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PoSumo
{
    public sealed partial class Systems_SumoArena : MonoBehaviour
    {
        /// Creates the full arena as child objects. Called by Awake() when the
        /// scene isn't baked, and by the editor bake pass (which then saves
        /// the children into the scene).
        public void Build()
        {
            var clay = new Color(0.72f, 0.57f, 0.4f);
            var clayLight = new Color(0.8f, 0.66f, 0.47f);
            var clayDark = new Color(0.55f, 0.42f, 0.3f);

            // --- Dohyo platform: top surface at y=0, sides slightly stepped.
            float half = groundWidth * 0.5f;
            _currentHalf = half;
            var platform = new GameObject("DohyoPlatform");
            _platform = platform.transform;
            platform.transform.SetParent(transform, false);
            platform.transform.localPosition = new Vector3(0f, -platformDrop * 0.5f, 0f);
            platform.transform.localScale = new Vector3(groundWidth, platformDrop, 1f);
            var psr = platform.AddComponent<SpriteRenderer>();
            psr.sprite = deluxe ? NoiseSprite(clay, 0.06f) : Box();
            psr.color = deluxe ? Color.white : clay;
            psr.sortingOrder = -5;
            var pcol = platform.AddComponent<BoxCollider2D>();
            pcol.sharedMaterial = SourcePhysMat("Ground_Clay", surfaceFriction, 0f);

            // Slightly wider base lip to suggest the mound shape.
            var lip = new GameObject("DohyoBase");
            _baseLip = lip.transform;
            lip.transform.SetParent(transform, false);
            lip.transform.localPosition = new Vector3(0f, -platformDrop + 0.08f, 0f);
            lip.transform.localScale = new Vector3(groundWidth + 0.7f, 0.16f, 1f);
            var lsr0 = lip.AddComponent<SpriteRenderer>();
            lsr0.sprite = Box();
            lsr0.color = clayDark;
            lsr0.sortingOrder = -4;

            // Packed-clay surface highlight.
            var surface = new GameObject("ClaySurface");
            _surface = surface.transform;
            surface.transform.SetParent(transform, false);
            surface.transform.localPosition = new Vector3(0f, -0.04f, 0f);
            surface.transform.localScale = new Vector3(groundWidth, 0.08f, 1f);
            var ssr = surface.AddComponent<SpriteRenderer>();
            ssr.sprite = Box();
            ssr.color = clayLight;
            ssr.sortingOrder = -4;

            // --- 2.5D Foreshortened clay top deck (visual only — zero collider change).
            BuildTopDeck(clayLight);

            // --- Lower arena floor (crowd level) + collider so fallers land.
            var floor = new GameObject("ArenaFloor");
            floor.transform.SetParent(transform, false);
            floor.transform.localPosition = new Vector3(0f, -platformDrop - 0.5f, 0f);
            floor.transform.localScale = new Vector3(floorWidth, 1f, 1f);
            var fsr = floor.AddComponent<SpriteRenderer>();
            fsr.sprite = Box();
            fsr.color = new Color(0.24f, 0.18f, 0.15f);
            fsr.sortingOrder = -6;
            var fcol = floor.AddComponent<BoxCollider2D>();
            fcol.sharedMaterial = SourcePhysMat("Floor", 0.8f, 0f);
            FloorCollider = fcol;

            // --- Shikiri-sen: the two white starting lines at ring center.
            for (int s = -1; s <= 1; s += 2)
            {
                var line = new GameObject(s < 0 ? "ShikiriLeft" : "ShikiriRight");
                line.transform.SetParent(transform, false);
                // INLAID, top edge flush with the clay. They used to be centred
                // 1.5 cm ABOVE the mat and 3.5 cm tall — and this is a side view,
                // so a line painted on the ground was being drawn as a white slab
                // standing on it. Two of them, bright white, at the middle of the
                // ring: reported as "white fragments lying on the mat" by someone
                // looking for a severed limb (2026-10-04). Sunk into the surface
                // band and toned toward the clay they read as paint.
                line.transform.localPosition =
                    new Vector3(s * SHIKIRI_OFFSET, -SHIKIRI_DEPTH * 0.5f, 0f);
                line.transform.localScale = new Vector3(SHIKIRI_WIDTH, SHIKIRI_DEPTH, 1f);
                var lsr = line.AddComponent<SpriteRenderer>();
                lsr.sprite = Box();
                lsr.color = new Color(0.90f, 0.85f, 0.74f);
                lsr.sortingOrder = -3;
                if (s < 0) _shikiriLeft = line.transform; else _shikiriRight = line.transform;
            }

            // --- Deluxe: gradient arena wall behind everything.
            if (deluxe)
            {
                var wall = new GameObject("ArenaWall");
                wall.transform.SetParent(transform, false);
                wall.transform.localPosition = new Vector3(0f, 4.4f, 0f);
                var wsr = wall.AddComponent<SpriteRenderer>();
                wsr.sprite = GradientSprite(WALL_TOP, WALL_BOTTOM);
                wsr.sortingOrder = -12;
                SizeToMetres(wsr, floorWidth, 12f);

                // Below the wall: the dark well the front tiers stand in. The
                // wall stops at y = -1.6 and the tiers leave gaps between their
                // faces, so without this the camera's clear colour shows through
                // them and under the last tier in every wide shot.
                var pit = new GameObject("ArenaPit");
                pit.transform.SetParent(transform, false);
                pit.transform.localPosition = new Vector3(0f, -7.6f, 0f);
                pit.transform.localScale = new Vector3(floorWidth, 12f, 1f);
                var pitRenderer = pit.AddComponent<SpriteRenderer>();
                pitRenderer.sprite = Box();
                pitRenderer.color = new Color(0.115f, 0.09f, 0.085f);
                pitRenderer.sortingOrder = -12;

                // Timber frame: posts and one head rail, a shade darker than the
                // wall behind them. This is ALL the wall carries. The placeholder
                // grid is gone, and so are the four saturated banners — at
                // gameplay framing the top of frame cut each banner off a short
                // way up, so what reached the screen was an unexplained ochre
                // block with a cream square in one corner. A post cropped by the
                // frame still reads as a post.
                var timber = new Color(0.25f, 0.19f, 0.165f);
                for (int postIndex = -3; postIndex <= 3; postIndex++)
                {
                    if (postIndex == 0)
                    {
                        continue;   // nothing dead centre behind the bout
                    }
                    var post = new GameObject("ArenaPost");
                    post.transform.SetParent(transform, false);
                    post.transform.localPosition = new Vector3(postIndex * 4.6f, 4.4f, 0f);
                    post.transform.localScale = new Vector3(0.26f, 12f, 1f);
                    var postRenderer = post.AddComponent<SpriteRenderer>();
                    postRenderer.sprite = Box();
                    postRenderer.color = timber;
                    postRenderer.sortingOrder = -11;
                }
                var headRail = new GameObject("ArenaRail");
                headRail.transform.SetParent(transform, false);
                headRail.transform.localPosition = new Vector3(0f, 3.3f, 0f);
                headRail.transform.localScale = new Vector3(floorWidth, 0.16f, 1f);
                var headRailRenderer = headRail.AddComponent<SpriteRenderer>();
                headRailRenderer.sprite = Box();
                headRailRenderer.color = timber;
                headRailRenderer.sortingOrder = -11;
            }

            // --- Warm gridded backdrop (1 m cells, heavy line each 5 m).
            //
            // Spans y = -8.8 to 11.2. It used to be centred at 4.4 with a height of
            // 12, i.e. it stopped at y = -1.6 — barely below the crowd floor at
            // -1.1. That is the source of the black band under the dohyo: at the
            // portrait aspect the camera sits near y = 0 with an ortho around 5-7,
            // so it sees down to roughly y = -7, and everything past -1.6 was
            // simply nothing being drawn.
            //
            // Extending DOWN rather than tightening the camera is the fix that
            // works — see the measured dead end recorded on
            // Systems_CameraFollow.feetDrop. It costs one tiled sprite's worth of
            // extra area on a renderer that is already in the scene, behind
            // everything at sortingOrder -10.
            //
            // PLAIN ARENAS ONLY since 2026-10-04. The grid is a placeholder: in the
            // deluxe arena it was a 1 m graph-paper lattice drawn over the back of
            // the hall, and it only looked like the backdrop because the real wall
            // was a 1 m strip (see SizeToMetres). With the wall the right size the
            // deluxe arena is covered top to bottom by wall + pit and needs none.
            if (!deluxe)
            {
                var grid = new GameObject("Grid");
                grid.transform.SetParent(transform, false);
                grid.transform.localPosition = new Vector3(0f, 1.2f, 0f);
                var gsr2 = grid.AddComponent<SpriteRenderer>();
                gsr2.sprite = GridSprite();
                gsr2.drawMode = SpriteDrawMode.Tiled;
                gsr2.size = new Vector2(floorWidth, 20f);
                gsr2.sortingOrder = -10;
            }

            if (!showPosts) return;

            // --- Back gallery: a full-width row of darkened spectators behind
            // the fight so the portrait crop doesn't read as an empty wall.
            var galleryKimono = new[]
            {
                new Color(0.25f, 0.18f, 0.28f), new Color(0.17f, 0.24f, 0.3f),
                new Color(0.3f, 0.2f, 0.17f), new Color(0.2f, 0.27f, 0.21f),
                new Color(0.28f, 0.25f, 0.18f)
            };
            var galleryShade = new Color(0.34f, 0.27f, 0.235f);
            const float GALLERY_BODY_W = 0.40f;
            const float GALLERY_BODY_H = 0.52f;
            int gallerySeats = Mathf.FloorToInt(floorWidth / 0.6f);
            for (int gallerySeatIndex = 0; gallerySeatIndex < gallerySeats; gallerySeatIndex++)
            {
                float gx = -floorWidth * 0.5f + 0.4f + gallerySeatIndex * 0.6f;
                float jitter = ((gallerySeatIndex * 13) % 5) * 0.025f;
                var c = galleryKimono[(gallerySeatIndex * 7) % galleryKimono.Length];

                // Rounded shoulders, not a box, and pulled most of the way toward
                // the wall colour. These sit directly behind the fighters at head
                // and chest height: as saturated kimono-coloured rectangles they
                // were the busiest thing in the frame and read as blocks. A figure
                // here only has to say "people are watching"; the eye belongs on
                // the bout. Opaque as well — the old 0.85 alpha bought nothing over
                // a flat wall and cost a blended layer across the whole width.
                var gbody = new GameObject("GallerySpectator");
                gbody.transform.SetParent(transform, false);
                gbody.transform.localPosition = new Vector3(gx, 0.18f + jitter, 0f);
                gbody.transform.localScale = new Vector3(GALLERY_BODY_W, GALLERY_BODY_H, 1f);
                var gsr = gbody.AddComponent<SpriteRenderer>();
                gsr.sprite = Circle();
                gsr.color = new Color(Mathf.Lerp(c.r, galleryShade.r, 0.62f),
                                      Mathf.Lerp(c.g, galleryShade.g, 0.62f),
                                      Mathf.Lerp(c.b, galleryShade.b, 0.62f), 1f);
                gsr.sortingOrder = -9;

                var ghead = new GameObject("Head");
                ghead.transform.SetParent(gbody.transform, false);
                ghead.transform.localScale =
                    new Vector3(0.2f / GALLERY_BODY_W, 0.2f / GALLERY_BODY_H, 1f);
                ghead.transform.localPosition = new Vector3(0f, 0.6f, 0f);
                var ghsr = ghead.AddComponent<SpriteRenderer>();
                ghsr.sprite = Circle();
                ghsr.color = new Color(0.44f, 0.36f, 0.31f, 1f);
                ghsr.sortingOrder = -9;
            }

            // --- Tawara: straw bales at the ring edges.
            var straw = new Color(0.78f, 0.68f, 0.42f);
            var strawDark = new Color(0.62f, 0.53f, 0.3f);
            for (int s = -1; s <= 1; s += 2)
            {
                for (int b = 0; b < 2; b++)
                {
                    var bale = new GameObject((s < 0 ? "TawaraLeft" : "TawaraRight") + b);
                    bale.transform.SetParent(transform, false);
                    bale.transform.localPosition =
                        new Vector3(s * (ringHalfWidth - b * 0.24f), 0.08f, 0f);
                    bale.transform.localScale = new Vector3(0.3f, 0.17f, 1f);
                    var bsr = bale.AddComponent<SpriteRenderer>();
                    bsr.sprite = Box();
                    bsr.color = b == 0 ? strawDark : straw;
                    bsr.sortingOrder = -3 + b;
                    _tawara.Add(new TawaraRef { t = bale.transform, side = s, index = b });
                }
            }

            // --- Crowd: two seated rows each side at floor level, plus a raised
            // back row on step blocks. Deterministic palette by seat index.
            var kimono = new[]
            {
                new Color(0.45f, 0.3f, 0.5f), new Color(0.3f, 0.42f, 0.55f),
                new Color(0.55f, 0.35f, 0.28f), new Color(0.35f, 0.5f, 0.38f),
                new Color(0.5f, 0.45f, 0.3f), new Color(0.42f, 0.28f, 0.32f)
            };
            var skin = new Color(0.92f, 0.78f, 0.62f);
            float floorTop = -platformDrop;
            for (int s = -1; s <= 1; s += 2)
            {
                for (int row = 0; row < 2; row++)
                {
                    float rowY = floorTop + row * 0.3f;
                    float startX = half + 0.9f + row * 0.28f;
                    int seats = 6;
                    if (row == 1)
                    {
                        // Step block the back row sits on.
                        var step = new GameObject(s < 0 ? "StepLeft" : "StepRight");
                        step.transform.SetParent(transform, false);
                        step.transform.localPosition =
                            new Vector3(s * (startX + seats * 0.55f * 0.5f), rowY - 0.15f, 0f);
                        step.transform.localScale = new Vector3(seats * 0.55f + 0.6f, 0.3f, 1f);
                        var stsr = step.AddComponent<SpriteRenderer>();
                        stsr.sprite = Box();
                        stsr.color = new Color(0.2f, 0.15f, 0.13f);
                        stsr.sortingOrder = -8;
                    }
                    for (int seatIndex = 0; seatIndex < seats; seatIndex++)
                    {
                        float px = s * (startX + seatIndex * 0.55f);
                        int idx = (s + 1) * 7 + row * 13 + seatIndex * 5;
                        var c = kimono[idx % kimono.Length];
                        if (row == 1) c *= 0.75f;

                        var body = new GameObject("Spectator");
                        body.transform.SetParent(transform, false);
                        body.transform.localPosition = new Vector3(px, rowY + 0.19f, 0f);
                        body.transform.localScale = new Vector3(0.34f, 0.38f, 1f);
                        var bsr2 = body.AddComponent<SpriteRenderer>();
                        bsr2.sprite = Box();
                        bsr2.color = new Color(c.r, c.g, c.b, 1f);
                        bsr2.sortingOrder = row == 0 ? -6 : -7;

                        var head = new GameObject("Head");
                        head.transform.SetParent(body.transform, false);
                        head.transform.localScale = new Vector3(0.2f / 0.34f, 0.2f / 0.38f, 1f);
                        head.transform.localPosition = new Vector3(0f, 0.75f, 0f);
                        var hsr = head.AddComponent<SpriteRenderer>();
                        hsr.sprite = Circle();
                        hsr.color = row == 1 ? skin * 0.8f : skin;
                        hsr.sortingOrder = bsr2.sortingOrder;
                    }
                }
            }

            // --- Deluxe stadium dressing.
            if (deluxe)
            {
                // Spotlight pools on the ring.
                var cone = ConeSprite();
                foreach (float sx in new[] { -1.2f, 1.2f })
                {
                    var spot = new GameObject("Spotlight");
                    spot.transform.SetParent(transform, false);
                    spot.transform.localPosition = new Vector3(sx, 0f, 0f);
                    spot.transform.localScale = new Vector3(3.4f, 6.2f, 1f);
                    var ssr2 = spot.AddComponent<SpriteRenderer>();
                    ssr2.sprite = cone;
                    ssr2.sortingOrder = -2;
                }

                // Lantern row under the roof.
                for (int index = 0; index < 5; index++)
                {
                    float lx = Mathf.Lerp(-(half + 1.2f), half + 1.2f, index / 4f);
                    var halo = new GameObject("LanternHalo");
                    halo.transform.SetParent(transform, false);
                    halo.transform.localPosition = new Vector3(lx, 5.55f, 0f);
                    halo.transform.localScale = new Vector3(0.55f, 0.55f, 1f);
                    var hsr2 = halo.AddComponent<SpriteRenderer>();
                    hsr2.sprite = Circle();
                    hsr2.color = new Color(1f, 0.8f, 0.45f, 0.18f);
                    hsr2.sortingOrder = -6;
                    var lamp = new GameObject("Lantern");
                    lamp.transform.SetParent(transform, false);
                    lamp.transform.localPosition = new Vector3(lx, 5.55f, 0f);
                    lamp.transform.localScale = new Vector3(0.2f, 0.26f, 1f);
                    var lsr2 = lamp.AddComponent<SpriteRenderer>();
                    lsr2.sprite = Circle();
                    lsr2.color = new Color(1f, 0.85f, 0.55f, 0.95f);
                    lsr2.sortingOrder = -5;
                }

                // No wall banners — see the timber frame above for why.

                // Distant back-row crowd silhouettes on both sides.
                for (int s = -1; s <= 1; s += 2)
                {
                    for (int index = 0; index < 8; index++)
                    {
                        float px = s * (half + 0.7f + index * 0.42f);
                        var sil = new GameObject("CrowdSilhouette");
                        sil.transform.SetParent(transform, false);
                        sil.transform.localPosition = new Vector3(px, -platformDrop + 0.62f, 0f);
                        sil.transform.localScale = new Vector3(0.3f, 0.34f, 1f);
                        var ssr3 = sil.AddComponent<SpriteRenderer>();
                        ssr3.sprite = Circle();
                        ssr3.color = new Color(0.1f, 0.08f, 0.08f, 0.9f);
                        ssr3.sortingOrder = -9;
                    }
                }
            }

            // --- Tsuriyane: hanging roof with the four traditional fusa tassels.
            var roof = new GameObject("Tsuriyane");
            roof.transform.SetParent(transform, false);
            roof.transform.localPosition = new Vector3(0f, 6.4f, 0f);
            roof.transform.localScale = new Vector3(groundWidth + 3.5f, 0.5f, 1f);
            var rsr = roof.AddComponent<SpriteRenderer>();
            rsr.sprite = Box();
            rsr.color = new Color(0.3f, 0.17f, 0.13f);
            rsr.sortingOrder = -6;
            var ridge = new GameObject("TsuriyaneRidge");
            ridge.transform.SetParent(transform, false);
            ridge.transform.localPosition = new Vector3(0f, 6.77f, 0f);
            ridge.transform.localScale = new Vector3(groundWidth + 4.3f, 0.16f, 1f);
            var rid = ridge.AddComponent<SpriteRenderer>();
            rid.sprite = Box();
            rid.color = new Color(0.2f, 0.11f, 0.09f);
            rid.sortingOrder = -6;
            // Gilded eaves caps at both corners of the shrine roof.
            for (int side = -1; side <= 1; side += 2)
            {
                var cap = new GameObject(side < 0 ? "TsuriyaneCapL" : "TsuriyaneCapR");
                cap.transform.SetParent(transform, false);
                cap.transform.localPosition = new Vector3(side * (groundWidth * 0.5f + 2.1f), 6.77f, 0f);
                cap.transform.localScale = new Vector3(0.24f, 0.24f, 1f);
                var csr = cap.AddComponent<SpriteRenderer>();
                csr.sprite = Box();
                csr.color = new Color(0.88f, 0.72f, 0.30f);
                csr.sortingOrder = -5;
            }
            var fusa = new[]
            {
                new Color(0.12f, 0.12f, 0.12f), new Color(0.2f, 0.5f, 0.28f),
                new Color(0.75f, 0.2f, 0.16f), new Color(0.92f, 0.9f, 0.85f)
            };
            for (int index = 0; index < 4; index++)
            {
                float fx = Mathf.Lerp(-(half + 1.4f), half + 1.4f, index / 3f);
                var tassel = new GameObject("Fusa" + index);
                tassel.transform.SetParent(transform, false);
                tassel.transform.localPosition = new Vector3(fx, 5.9f, 0f);
                tassel.transform.localScale = new Vector3(0.12f, 0.5f, 1f);
                var tsr = tassel.AddComponent<SpriteRenderer>();
                tsr.sprite = Box();
                tsr.color = fusa[index];
                tsr.sortingOrder = -5;
            }

            BuildForegroundTiers();
        }

        /// Descending tiers of masu-seki box seating in FRONT of and below the
        /// dohyo, filling the screen between the crowd floor and the bottom of
        /// frame.
        ///
        /// **This exists to pay for `GameTuning.enableArenaBand`.** Confining the
        /// camera to a band raises the aspect the orthographic maths divides by,
        /// which is the only lever that shrinks the portrait dead space rather
        /// than moving it around — but it opens up vertical view that the arena
        /// had nothing to put in. Measured before this existed: the band rendered
        /// the fighters far larger and simultaneously looked WORSE, because the
        /// space it bought was filled with backdrop grid and nothing else.
        ///
        /// The dressing stopped at `ArenaFloor` (y = -platformDrop - 0.5, about
        /// -1.1). With the band on, ortho lands near 5.3 and the camera sits close
        /// to y = 0, so the frame runs to roughly y = -5.2. Everything between was
        /// empty. These four tiers cover exactly that gap.
        ///
        /// They are a LIT crowd since 2026-10-04: muted kimono colours on warm
        /// timber steps, darkening tier by tier toward the viewer. They started
        /// as near-black silhouettes on the reasoning that a hall's front rows
        /// sit between the viewer and the lit dohyo — true, and the result was
        /// that the lower third of every portrait frame, which the enlarged band
        /// never ended up needing, was a flat dark slab with black cut-outs in it
        /// that read as nothing being drawn. Same quads, same shared lit material
        /// and the same two atlas sprites, so the cost has not moved.
        ///
        /// **Sorting stays BELOW the fighters (negative orders).** A wrestler
        /// thrown off the dohyo lands on `ArenaFloor` at about y = -1.1, which
        /// overlaps the first tier. Drawing the crowd over him would hide the
        /// fighter at the most dramatic moment available; a small depth
        /// inconsistency is much the cheaper error.
#if UNITY_EDITOR
        /// Editor-only re-bake of JUST the foreground tiers.
        ///
        /// The arena is BAKED — an editor pass ran Build() once and the children
        /// were saved into the scene — and Build() does NOT clear what is already
        /// there, so re-running it on a baked scene duplicates the entire arena.
        /// Changing a tier colour therefore cannot be done by editing the constants
        /// alone; something has to replace the serialized objects. This removes the
        /// one subtree it owns and rebuilds it, which is the whole reason it exists
        /// rather than a call to Build().
        /// Public rather than internal because PoSumo.Editor is a SEPARATE
        /// assembly and `internal` is assembly-scoped, so the menu tool cannot
        /// see it otherwise. The `#if UNITY_EDITOR` above is what keeps it out
        /// of a player build.
        public void RebuildForegroundTiers()
        {
            Transform existing = transform.Find("ForegroundTiers");
            if (existing != null)
            {
                DestroyImmediate(existing.gameObject);
            }

            BuildForegroundTiers();
        }
#endif

        private void BuildForegroundTiers()
        {
            if (!deluxe)
            {
                return;
            }

            // Tier fronts, descending toward the viewer. Each is wider than the
            // one behind it so the tiers read as steps rather than as stripes.
            // The first tier starts exactly where ArenaFloor ends (-platformDrop
            // - 1 = -1.6); at -1.65 a 5 cm slot of the pit showed between them as
            // a dark hairline right across the frame.
            float[] tierY = { -1.6f, -2.5f, -3.5f, -4.7f };
            // Sized off the DOHYO, not off floorWidth. floorWidth is 34 m, and
            // with the band on the camera shows roughly 8 m across — so building
            // tiers to the floor's full span put ~500 spectator renderers outside
            // the frustum, six times the arena's entire existing crowd, for
            // nothing visible. These spans still overhang the widest shot
            // (wideOrtho 14 shows about 21 m) without paying for the rest.
            float baseSpan = groundWidth * 1.9f;
            float[] tierWidth = { baseSpan, baseSpan * 1.12f,
                                  baseSpan * 1.26f, baseSpan * 1.42f };
            // Darkening toward the viewer: the nearest tier is closest to pure
            // silhouette. Never fully black — a flat 0 reads as a hole in the
            // render rather than as a near object.
            // RAISED 2026-09-06. The old ramp (0.115 down to 0.042) was chosen so
            // the nearest tier sat close to pure silhouette, and against the lit
            // dohyo it read as an unlit void rather than as a stand with people in
            // it — measured on a live portrait capture, roughly a quarter of the
            // frame between the dohyo base and the dock was flat near-black. These
            // values keep the same darkening-toward-the-viewer gradient and stay
            // far below the dohyo's own brightness, so the tiers remain background;
            // they simply stop reading as a hole.
            float[] tierValue = { 0.20f, 0.155f, 0.115f, 0.082f };
            // Brightness of the people on each tier, as a multiplier on the
            // palette below. Still a ramp toward the viewer — that is the soft
            // gradient down the frame — but it ends at "dim", not at "black".
            float[] crowdValue = { 0.74f, 0.62f, 0.51f, 0.42f };
            // Muted on purpose: enough spread that the stand reads as individual
            // people, not enough to compete with two team colours on the dohyo.
            var tierKimono = new[]
            {
                new Color(0.50f, 0.36f, 0.44f), new Color(0.36f, 0.44f, 0.54f),
                new Color(0.56f, 0.42f, 0.32f), new Color(0.40f, 0.50f, 0.42f),
                new Color(0.55f, 0.50f, 0.38f), new Color(0.46f, 0.38f, 0.36f),
                new Color(0.62f, 0.58f, 0.52f)
            };
            var tierSkin = new Color(0.80f, 0.66f, 0.54f);

            var tierRoot = new GameObject("ForegroundTiers");
            tierRoot.transform.SetParent(transform, false);

            for (int tierIndex = 0; tierIndex < tierY.Length; tierIndex++)
            {
                float y = tierY[tierIndex];
                float width = tierWidth[tierIndex];
                float value = tierValue[tierIndex];
                // -2 nearest, -5 furthest: above ArenaFloor (-6) and the backdrop
                // (-12), below every body part.
                int sorting = -2 - (tierY.Length - 1 - tierIndex);

                // The step face itself.
                var step = new GameObject("Tier" + tierIndex);
                step.transform.SetParent(tierRoot.transform, false);
                // Each face runs down to the top of the next tier, so the stand is
                // one continuous surface. They were a fixed 0.9 m against spacings
                // of 0.9, 1.0 and 1.2, which left slots of pit between tiers.
                float faceHeight = tierIndex + 1 < tierY.Length
                    ? y - tierY[tierIndex + 1] + 0.04f
                    : 1.4f;
                step.transform.localPosition = new Vector3(0f, y - faceHeight * 0.5f, 0f);
                step.transform.localScale = new Vector3(width, faceHeight, 1f);
                var stepRenderer = step.AddComponent<SpriteRenderer>();
                stepRenderer.sprite = Box();
                // Warm timber, lifted well clear of the pit behind it.
                stepRenderer.color = new Color(value * 1.55f, value * 1.22f, value * 1.02f, 1f);
                stepRenderer.sortingOrder = sorting;

                // A slightly lighter rail along the top edge, which is what makes
                // a step read as a step instead of as a band of flat colour.
                var rail = new GameObject("TierRail" + tierIndex);
                rail.transform.SetParent(tierRoot.transform, false);
                rail.transform.localPosition = new Vector3(0f, y, 0f);
                rail.transform.localScale = new Vector3(width, 0.07f, 1f);
                var railRenderer = rail.AddComponent<SpriteRenderer>();
                railRenderer.sprite = Box();
                railRenderer.color = new Color(value * 2.5f, value * 2.05f, value * 1.65f, 1f);
                railRenderer.sortingOrder = sorting;

                // Seated silhouettes along the tier. Deterministic spacing and
                // jitter from the index — no Random, so the arena is identical
                // every time it is built and a screenshot diff stays meaningful.
                // Seat COUNT is derived from the tier's width at a fixed human
                // pitch, never chosen as a constant. floorWidth is 34 m, so the
                // first pass's flat "10 seats" spread ten figures over 35 m — one
                // person every 3.5 metres, which rendered as two lonely
                // silhouettes in an empty stand. 0.6 m matches the pitch the
                // existing floor-level crowd is built at.
                const float SEAT_PITCH = 0.42f;
                int seats = Mathf.Max(4, Mathf.RoundToInt(width / SEAT_PITCH));
                float spacing = width / seats;
                for (int seatIndex = 0; seatIndex < seats; seatIndex++)
                {
                    // Deterministic pseudo-jitter: a hash of the seat index, not
                    // Random.value, so rebuilding the arena reproduces it exactly.
                    int hash = (seatIndex * 37 + tierIndex * 101) % 17;
                    float jitter = (hash / 17f - 0.5f) * spacing * 0.5f;
                    float px = -width * 0.5f + spacing * (seatIndex + 0.5f) + jitter;
                    // Shoulders overlap at this pitch, which is the point: a crowd
                    // is a continuous mass with heads on top, not a row of evenly
                    // spaced blocks. The first pass used a 0.34 body on a 0.6
                    // pitch and read as fence posts.
                    float scale = 0.26f + (hash % 5) * 0.022f;
                    // Vertical stagger as well as horizontal, so the head line is
                    // broken up — an even head line is what makes a crowd read as
                    // a repeated sprite.
                    float lift = ((hash % 7) / 7f - 0.5f) * 0.05f;

                    // Colour from a second hash so it does not march in step with
                    // the size and stagger above, and a small per-seat brightness
                    // wobble so a row is not one flat value.
                    Color kimono = tierKimono[(seatIndex * 5 + tierIndex * 3 + hash) % tierKimono.Length];
                    float light = crowdValue[tierIndex] * (0.9f + (hash % 4) * 0.05f);

                    // Shoulders as an ellipse resting on the rail: the Circle
                    // sprite, so the whole stand is still two atlas sprites.
                    var body = new GameObject("TierSpectator");
                    body.transform.SetParent(tierRoot.transform, false);
                    body.transform.localPosition = new Vector3(px, y + scale * 0.44f + lift, 0f);
                    body.transform.localScale = new Vector3(scale * 1.3f, scale, 1f);
                    var bodyRenderer = body.AddComponent<SpriteRenderer>();
                    bodyRenderer.sprite = Circle();
                    bodyRenderer.color = new Color(kimono.r * light, kimono.g * light, kimono.b * light, 1f);
                    bodyRenderer.sortingOrder = sorting;

                    var head = new GameObject("TierHead");
                    head.transform.SetParent(tierRoot.transform, false);
                    head.transform.localPosition =
                        new Vector3(px, y + scale + scale * 0.1f + lift, 0f);
                    head.transform.localScale = new Vector3(scale * 0.42f, scale * 0.42f, 1f);
                    var headRenderer = head.AddComponent<SpriteRenderer>();
                    headRenderer.sprite = Circle();
                    headRenderer.color = new Color(tierSkin.r * light, tierSkin.g * light, tierSkin.b * light, 1f);
                    headRenderer.sortingOrder = sorting;
                }
            }
        }
    }
}
