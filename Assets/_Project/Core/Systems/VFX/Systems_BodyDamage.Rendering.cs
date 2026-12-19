using System.Collections.Generic;
using UnityEngine;

namespace PoSumo
{
    public sealed partial class Systems_BodyDamage : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetDamageCounters()
        {
            DecapitationCount = 0;
            LimbLossCount = 0;
        }

        /// One bleeding cut end. Stored in the PART's local space, not world space,
        /// so the spray origin rides the stump as the fighter moves and rides the
        /// severed limb as it tumbles away — a world-space origin would leave both
        /// jets hanging in the air where the limb used to be.
        private struct Bleeder
        {
            public Rigidbody2D part;
            public Vector2 localPoint;
            public Vector2 localDir;
            public float startTime;
            public float duration;
            public float nextEmit;
            public int peakDroplets;    // per puff at t=0
            public float peakInterval;  // seconds between puffs at t=0
            public float jetSpeed;      // droplet speed multiplier at full flow
            public float jetWidth;      // metres, the arterial column at full pressure
            public int jet;             // Systems_BloodJets handle, -1 = droplets only
        }

        private readonly List<Bleeder> _bleeders = new List<Bleeder>();

        /// Opens one end of a break: an immediate spray, then a timed bleed.
        ///
        /// Direction is centre-of-mass -> break point, so each end sprays AWAY from
        /// its own body. Applied to the stump and the severed limb separately, that
        /// gives the two opposed jets: the body sprays out of its socket, the loose
        /// limb sprays out of its cut.
        private void OpenBleed(Rigidbody2D part, Vector3 breakPoint)
        {
            OpenBleed(part, breakPoint, Vector2.zero, severBurstDroplets, bleedSeconds,
                      bleedDroplets, bleedInterval, severJetSpeed, limbJetWidth);
        }

        /// Opens one cut end: an immediate burst, then a bleed that DECAYS from a
        /// hard pour to a trickle over `duration`.
        ///
        /// `dirOverride` is for cuts whose outward direction is not simply
        /// centre-of-mass -> break point — a severed head's wound faces its own
        /// local down, wherever the head has tumbled to.
        private void OpenBleed(Rigidbody2D part, Vector3 breakPoint, Vector2 dirOverride,
                               int burst, float duration, int peakDroplets, float peakInterval,
                               float jetSpeed, float jetWidth)
        {
            if (part == null) return;

            Vector2 outward = dirOverride;
            if (outward.sqrMagnitude < 1e-6f)
            {
                outward = (Vector2)breakPoint - part.worldCenterOfMass;
                if (outward.sqrMagnitude < 1e-6f) outward = Vector2.up;
            }
            outward.Normalize();

            // Step the mouth of the wound OUT of the part's own colliders. A joint
            // anchor sits inside the parent's collider (the shoulder is inside the
            // chest box), and a particle born inside a collider hits it on its first
            // step: the jet would die at birth and every droplet would splash back
            // onto the stump. The part is rigid, so the offset is computed once and
            // stored in its local space.
            Vector3 mouth = breakPoint;
            for (int step = 0; step < 16 && part.OverlapPoint(mouth); step++)
            {
                mouth += (Vector3)(outward * 0.01f);
            }

            Systems_DustPuff.BloodSpray(mouth, outward, burst, jetSpeed);

            _bleeders.Add(new Bleeder
            {
                jetSpeed = jetSpeed,
                jetWidth = jetWidth,
                jet = Systems_BloodJets.Open(),
                part = part,
                localPoint = part.transform.InverseTransformPoint(mouth),
                localDir = part.transform.InverseTransformDirection(outward),
                startTime = Time.time,
                duration = duration,
                nextEmit = Time.time + peakInterval,
                peakDroplets = peakDroplets,
                peakInterval = peakInterval,
            });
        }

        /// Drives every open cut end. Droplets that land are stamped permanently by
        /// Systems_RingBlood — on the mat if they hit the clay, on the struck part
        /// via SplashAt if they hit a fighter — so the mess accumulates on both.
        private void TickBleeders()
        {
            for (int bleederIndex = _bleeders.Count - 1; bleederIndex >= 0; bleederIndex--)
            {
                Bleeder bleeder = _bleeders[bleederIndex];
                float age = Time.time - bleeder.startTime;
                if (bleeder.part == null || age >= bleeder.duration)
                {
                    Systems_BloodJets.Close(bleeder.jet);
                    _bleeders.RemoveAt(bleederIndex);
                    continue;
                }

                Transform partTransform = bleeder.part.transform;
                Vector3 mouth = partTransform.TransformPoint(bleeder.localPoint);
                Vector2 outward = partTransform.TransformDirection(bleeder.localDir);

                // A limb kicked off the dohyo keeps its clock but stops spraying:
                // below the mat there is nothing for the stream to land on, so its
                // nodes free-fall their whole lifetime and drew metre-long strings
                // down through the crowd.
                if (_arena != null && _arena.InverseTransformPoint(mouth).y < BELOW_ARENA_LOCAL_Y)
                {
                    continue;
                }

                // Arterial pressure: a heartbeat riding the (1-t)^2 decay. It drives
                // BOTH the jet column and the droplets, so the squirt and the mess
                // it makes pulse together.
                float pressure = Systems_BloodJets.Pressure(age, bleeder.duration);

                // The jet is driven EVERY frame — it is a continuous column whose
                // nodes must leave the wound as it moves, or a swinging stump would
                // draw a dotted line.
                if (bleeder.jet >= 0)
                {
                    float speed = Mathf.Lerp(jetSpeedTrough, jetSpeedPeak, pressure) * bleeder.jetSpeed;
                    float width = bleeder.jetWidth * (0.55f + 0.6f * pressure);
                    Systems_BloodJets.Drive(bleeder.jet, mouth, outward, speed,
                                            bleeder.part.GetPointVelocity(mouth) * 0.9f,
                                            width, Time.deltaTime);
                }

                if (Time.time < bleeder.nextEmit) continue;

                // Squared falloff: it pours hard, drops off fast, then tails to a
                // trickle rather than stopping dead. Linear decay still read as a
                // steady leak for most of its life.
                float t = Mathf.Clamp01(age / Mathf.Max(0.01f, bleeder.duration));
                float flow = (1f - t) * (1f - t);

                int droplets = Mathf.Max(1, Mathf.RoundToInt(Mathf.Lerp(1f, bleeder.peakDroplets, pressure)));
                // Puffs also thin out, so the very end is the odd drop, not a
                // metronome of one-droplet bursts.
                float interval = Mathf.Lerp(bleeder.peakInterval * 4f, bleeder.peakInterval, flow);

                bleeder.nextEmit = Time.time + interval;
                _bleeders[bleederIndex] = bleeder;

                // Droplets leave at the same pulsing pressure as the column, so on
                // each beat the spray shoots and between beats it dribbles.
                float jet = Mathf.Lerp(1f, Mathf.Max(1f, bleeder.jetSpeed), pressure);
                Systems_DustPuff.BloodSpray(mouth, outward, droplets, jet);
            }
        }

        /// Drives every wound decal whose blood is still running or drying: steers
        /// its runs toward the CURRENT downhill while wet (a fighter who goes over
        /// has his blood run the new way, slowly, as liquid would), releases a drop
        /// from each run's bead on the schedule the shader is drawing, and writes
        /// the state back into the renderer colour. A dry decal is frozen and
        /// dropped from the list — it never costs another frame.
        private void TickWetDecals()
        {
            float now = Time.time;
            float steer = 1f - Mathf.Exp(-Time.deltaTime * 2.5f);
            for (int wetIndex = _wet.Count - 1; wetIndex >= 0; wetIndex--)
            {
                WetDecal wet = _wet[wetIndex];
                if (wet.renderer == null)
                {
                    _wet.RemoveAt(wetIndex);
                    continue;
                }
                float age = now - wet.bornAt;
                Transform decal = wet.renderer.transform;
                if (age < Systems_BloodDrips.WET_SECONDS)
                {
                    wet.angle = Mathf.LerpAngle(wet.angle, DownhillAngle(decal), steer);
                }
                float radians = wet.angle * Mathf.Deg2Rad;
                var runDirection = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
                wet.renderer.color = Systems_BloodDrips.Encode(age, runDirection, wet.seed, wet.streams, wet.strength);

                bool attached = !(wet.head && body != null && body.HeadDetached);
                if (wet.streams > 0 && age < Systems_BloodDrips.WET_SECONDS && attached)
                {
                    ReleaseDrops(ref wet, age, runDirection, decal);
                }

                if (age >= Systems_BloodDrips.DRY_SECONDS)
                {
                    _wet.RemoveAt(wetIndex);
                }
                else
                {
                    _wet[wetIndex] = wet;
                }
            }
        }

        /// World "down" expressed in the decal's own sprite space, as an angle.
        /// The FULL world-to-local matrix, scale and shear included, because that
        /// is the space the shader's UVs live in: a run drawn along this direction
        /// in UV comes out pointing straight down on screen however the limb is
        /// rotated or stretched.
        private static float DownhillAngle(Transform decal)
        {
            Vector3 down = decal.worldToLocalMatrix.MultiplyVector(Vector3.down);
            return Mathf.Atan2(down.y, down.x) * Mathf.Rad2Deg;
        }

        /// One drop off each run whose bead has filled since the last frame.
        private void ReleaseDrops(ref WetDecal wet, float age, Vector2 runDirection, Transform decal)
        {
            for (int streamIndex = 0; streamIndex < wet.streams; streamIndex++)
            {
                Systems_BloodDrips.Stream stream = Systems_BloodDrips.StreamAt(wet.seed, streamIndex);
                int due = Mathf.FloorToInt(Systems_BloodDrips.DropProgress(stream, age));
                int released = streamIndex == 0 ? wet.drops0 : streamIndex == 1 ? wet.drops1 : wet.drops2;
                if (due <= released)
                {
                    continue;
                }
                if (streamIndex == 0) wet.drops0 = due;
                else if (streamIndex == 1) wet.drops1 = due;
                else wet.drops2 = due;

                Vector3 tip = decal.TransformPoint(Systems_BloodDrips.TipLocal(stream, runDirection, age));
                // Let go from just BELOW the body it is running on: a drop born
                // inside its own part's collider would hit it on the first step and
                // splash straight back where it started.
                if (wet.part != null)
                {
                    for (int step = 0; step < 24 && wet.part.OverlapPoint(tip); step++)
                    {
                        tip.y -= 0.01f;
                    }
                }
                Vector2 carry = wet.part != null ? wet.part.GetPointVelocity(tip) : Vector2.zero;
                float size = Mathf.Clamp(stream.width * 2f * wet.quadSize * 1.3f, 0.016f, 0.05f);
                Systems_DustPuff.BloodDrip(tip, carry + new Vector2(0f, -0.25f), size);
            }
        }

        /// Convert a world hit into the space the decal will be parented in.
        ///
        /// Head marks go on Agent_BipedBody.HeadDecalAnchor, whose world scale is 1,
        /// so its local units are METRES and the clamp is a plain radius. Limb and
        /// torso marks go on the part's art transform, whose units are the sprite's,
        /// so those clamp against the sprite rect instead.
        private Vector2 LocalPointFor(int partIndex, SpriteRenderer host, Vector3 worldPoint)
        {
            Transform anchor = AnchorFor(partIndex, host);
            Vector2 local = anchor.InverseTransformPoint(worldPoint);
            if (partIndex < 0)
            {
                // Keep it on the face: the head hitbox is a good deal wider than the
                // drawn photo, so raw contacts land beside it.
                return Vector2.ClampMagnitude(local, headDecalRadius);
            }
            return ClampToSprite(host, local);
        }

        /// Where a decal for this part gets parented.
        private Transform AnchorFor(int partIndex, SpriteRenderer host)
        {
            if (partIndex < 0 && body.HeadDecalAnchor != null)
            {
                return body.HeadDecalAnchor;
            }
            return host.transform;
        }

        /// Pull a local-space point inside the host sprite's own rect.
        ///
        /// `inset` keeps the blob's CENTRE away from the very edge so the decal sits
        /// on the art rather than half-hanging off it. Sprite bounds are in the
        /// sprite's own units before the transform's scale, which is exactly the
        /// space localPosition is expressed in, so no scale conversion is needed.
        private static Vector2 ClampToSprite(SpriteRenderer host, Vector2 local)
        {
            if (host.sprite == null)
            {
                return local;
            }
            const float INSET = 0.72f;
            Vector3 extents = host.sprite.bounds.extents;
            return new Vector2(
                Mathf.Clamp(local.x, -extents.x * INSET, extents.x * INSET),
                Mathf.Clamp(local.y, -extents.y * INSET, extents.y * INSET));
        }

        private SpriteRenderer RendererFor(int partIndex)
        {
            if (partIndex < 0)
            {
                return body.HeadRenderer;
            }
            if (body.ArtRenderers == null || partIndex >= body.ArtRenderers.Length)
            {
                return null;
            }
            return body.ArtRenderers[partIndex];
        }

        private void Paint(Mark mark)
        {
            SpriteRenderer host = RendererFor(mark.partIndex);
            if (host == null)
            {
                return;
            }

            // Recycle rather than grow without bound — a long tournament would
            // otherwise leave hundreds of renderers on a body.
            while (_decals.Count >= maxDecals && _decals.Count > 0)
            {
                GameObject oldest = _decals[0];
                _decals.RemoveAt(0);
                if (oldest != null)
                {
                    Destroy(oldest);
                }
            }

            Transform anchor = AnchorFor(mark.partIndex, host);
            var go = new GameObject(mark.blood ? "Blood" : "Bruise");
            go.transform.SetParent(anchor, false);
            go.transform.localPosition = new Vector3(mark.localPoint.x, mark.localPoint.y, 0f);
            go.transform.localRotation = Quaternion.Euler(0f, 0f, Random.Range(0f, 360f));

            // Body parts carry extreme non-uniform scale (a shin is 0.11 x 0.38), so
            // a uniform local scale would smear the decal into a streak. Divide the
            // wanted world size back out through the host's own scale to keep it round.
            float size = Mathf.Lerp(maxSize * 0.45f, maxSize, mark.strength);
            Material wound = mark.blood ? Systems_BloodDrips.WoundMaterial() : null;
            if (wound != null)
            {
                // The wound is drawn small in its quad so the runs have room: the
                // quad is the wound's diameter divided by its UV diameter. A plain
                // spot fills its quad and is drawn a little tighter than the old
                // soft blob, whose visible edge sat well inside its sprite.
                float uvRadius = mark.streams > 0
                    ? Systems_BloodDrips.STREAMED_WOUND_RADIUS
                    : Systems_BloodDrips.SPOT_WOUND_RADIUS;
                if (mark.streams == 0) size *= 0.75f;
                size /= 2f * uvRadius;
                // NOT randomly rotated, unlike a bruise. A rotated child of a
                // non-uniformly scaled part (a shin is 0.11 x 0.38) is SHEARED, and
                // dividing the size by lossyScale only squares it up when the axes
                // line up. On a small soft bruise the skew never showed; on a wound
                // quad several times the wound's size it turned the stump on a
                // pelvis into a 1.3 x 0.6 m smear of red shards. Variety comes from
                // the seed, and the run direction from gravity, so nothing is lost.
                go.transform.localRotation = Quaternion.identity;
            }
            Vector3 lossy = anchor.lossyScale;
            go.transform.localScale = new Vector3(
                Mathf.Approximately(lossy.x, 0f) ? size : size / Mathf.Abs(lossy.x),
                Mathf.Approximately(lossy.y, 0f) ? size : size / Mathf.Abs(lossy.y),
                1f);

            var renderer = go.AddComponent<SpriteRenderer>();
            renderer.sprite = BruiseSprite();
            renderer.sharedMaterial = host.sharedMaterial;
            renderer.sortingOrder = host.sortingOrder + 1;

            // Head decals are clipped to the face's own alpha silhouette. The
            // face photo is a cut-out with transparent margins and its hitbox is
            // wider than the drawing, so an unclipped blob landing near the edge
            // rendered over empty space and read as blood floating beside the
            // head. Clamping the position helped but could not fix it: the head
            // is not a circle, and the clamp radius that keeps a blob inside the
            // jaw also keeps it off the cheekbones.
            if (mark.partIndex < 0 && body.HeadMask != null)
            {
                renderer.maskInteraction = SpriteMaskInteraction.VisibleInsideMask;
            }
            _decals.Add(go);

            if (wound != null)
            {
                PaintWound(mark, renderer, wound, size);
                return;
            }
            renderer.color = mark.blood
                // Blood: dark red, nearly opaque, and it stays.
                ? new Color(0.42f, 0.02f, 0.03f, Mathf.Lerp(0.5f, 0.92f, mark.strength))
                // Bruise: pure darkening, no hue of its own, so it works on every
                // fighter colour and on the photographic faces alike.
                : new Color(0.05f, 0.02f, 0.05f,
                            Mathf.Lerp(minOpacityPerHit, maxOpacityPerHit, mark.strength));
        }

        /// A blood mark as a PoSumo/BloodWound decal. The renderer colour carries
        /// its state (Systems_BloodDrips.Encode); a wound still wet is handed to
        /// TickWetDecals. A REPLAYED mark keeps its original birth time, so a cut
        /// from the quarter-final shows up in the semi already run and dried
        /// instead of bleeding again.
        private void PaintWound(Mark mark, SpriteRenderer renderer, Material wound, float quadSize)
        {
            renderer.sprite = Systems_BloodDrips.QuadSprite();
            renderer.sharedMaterial = wound;

            Transform decal = renderer.transform;
            float angle = DownhillAngle(decal);
            float age = Time.time - mark.bornAt;
            float radians = angle * Mathf.Deg2Rad;
            renderer.color = Systems_BloodDrips.Encode(age, new Vector2(Mathf.Cos(radians), Mathf.Sin(radians)),
                                                       mark.seed, mark.streams, mark.strength);
            if (age >= Systems_BloodDrips.DRY_SECONDS)
            {
                return;
            }

            bool head = mark.partIndex < 0;
            Rigidbody2D part = head
                ? body.Chest
                : (body.Parts != null && mark.partIndex < body.Parts.Length ? body.Parts[mark.partIndex] : null);
            // Drops already released before a replay stay released.
            int already = 0;
            if (mark.streams > 0)
            {
                already = Mathf.FloorToInt(Systems_BloodDrips.DropProgress(
                    Systems_BloodDrips.StreamAt(mark.seed, 0), age));
            }
            _wet.Add(new WetDecal
            {
                renderer = renderer,
                part = part,
                bornAt = mark.bornAt,
                angle = angle,
                quadSize = quadSize,
                strength = mark.strength,
                seed = mark.seed,
                streams = mark.streams,
                head = head,
                drops0 = already,
                drops1 = already,
                drops2 = already,
            });
        }

        /// Soft radial blob with a slightly bitten edge — a clean circle reads as a
        /// sticker rather than a mark under the skin.
        private static Sprite BruiseSprite()
        {
            if (_bruiseSprite != null)
            {
                return _bruiseSprite;
            }
            const int S = 64;
            var tex = new Texture2D(S, S, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                name = "PoSumo_Bruise",
            };
            var centre = new Vector2(S * 0.5f, S * 0.5f);
            float radius = S * 0.5f;
            for (int rowIndex = 0; rowIndex < S; rowIndex++)
            {
                for (int columnIndex = 0; columnIndex < S; columnIndex++)
                {
                    var p = new Vector2(columnIndex + 0.5f, rowIndex + 0.5f);
                    Vector2 d = p - centre;
                    float angle = Mathf.Atan2(d.y, d.x);
                    // Wobble the radius so the outline is irregular.
                    float wobble = 1f + 0.16f * Mathf.Sin(angle * 3f) + 0.1f * Mathf.Sin(angle * 5f + 1.3f);
                    float dist = d.magnitude / (radius * wobble);
                    float a = Mathf.Clamp01(1f - dist);
                    // Squared falloff: dense core, soft edge.
                    tex.SetPixel(columnIndex, rowIndex, new Color(1f, 1f, 1f, a * a));
                }
            }
            tex.Apply();
            _bruiseSprite = Sprite.Create(tex, new Rect(0, 0, S, S), new Vector2(0.5f, 0.5f), S,
                                          0, SpriteMeshType.FullRect);
            return _bruiseSprite;
        }
    }
}
