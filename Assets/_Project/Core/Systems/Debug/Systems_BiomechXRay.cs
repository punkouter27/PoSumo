using UnityEngine;
using UnityEngine.InputSystem;

namespace PoSumo
{
    /// Analytical 2D Inverse Kinematics helper + live Biomechanics X-Ray telemetry overlay (item #11).
    /// - `SolveTwoBoneIK` provides exact 2D knee/elbow joint coordinates for ceremonial bows,
    ///   foot-plant visual polish, and victory poses without touching Physics2D.
    /// - Press `F4` to toggle a live Biomechanics X-Ray displaying Center-of-Mass (CoM),
    ///   Capture-Point (x_CP = x_CoM + v_x / sqrt(g / h)), and ground-reaction load vectors.
    public sealed class Systems_BiomechXRay : MonoBehaviour
    {
        public const float GRAVITY = 9.81f;

        public static bool Visible { get; private set; }
        public void Toggle() => Visible = !Visible;

        public struct BiomechSnapshot
        {
            public Vector2 CenterOfMass;
            public Vector2 ComVelocity;
            public float CapturePointX;
            public float SupportCenterX;
            public float StabilityMargin;
            public float MeanJointLoad01;
        }

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private LineRenderer _comLineA;
        private LineRenderer _comLineB;
        private LineRenderer _grfNearA, _grfFarA, _grfNearB, _grfFarB;
        private LineRenderer _gripLineA, _gripLineB;
        private Material _lineMat;

        public BiomechSnapshot LastA { get; private set; }
        public BiomechSnapshot LastB { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Visible = false;

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
                _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
            }

            Shader sh = Shader.Find("Sprites/Default");
            _lineMat = new Material(sh != null ? sh : Shader.Find("Universal Render Pipeline/2D/Sprite-Unlit-Default"));
            _comLineA = CreateOverlayLine("BiomechXRay_A", new Color(0.28f, 0.92f, 0.65f, 0.85f));
            _comLineB = CreateOverlayLine("BiomechXRay_B", new Color(0.95f, 0.56f, 0.25f, 0.85f));
            _grfNearA = CreateVectorLine("GRF_NearA", new Color(0.2f, 1f, 0.5f, 0.9f));
            _grfFarA = CreateVectorLine("GRF_FarA", new Color(0.2f, 0.9f, 0.4f, 0.7f));
            _grfNearB = CreateVectorLine("GRF_NearB", new Color(1f, 0.6f, 0.2f, 0.9f));
            _grfFarB = CreateVectorLine("GRF_FarB", new Color(0.9f, 0.5f, 0.15f, 0.7f));
            _gripLineA = CreateVectorLine("GripTension_A", new Color(1f, 0.22f, 0.35f, 0.95f));
            _gripLineB = CreateVectorLine("GripTension_B", new Color(1f, 0.22f, 0.35f, 0.95f));
        }

        private void Update()
        {
            if (Keyboard.current != null && Keyboard.current.f4Key.wasPressedThisFrame)
            {
                Visible = !Visible;
            }
        }

        private void LateUpdate()
        {
            if (_bodyA != null) LastA = ComputeSnapshot(_bodyA);
            if (_bodyB != null) LastB = ComputeSnapshot(_bodyB);

            UpdateLine(_comLineA, LastA, Visible && _bodyA != null);
            UpdateLine(_comLineB, LastB, Visible && _bodyB != null);
            UpdateGrfVector(_grfNearA, _bodyA != null ? _bodyA.FootNear : null, _bodyA != null ? _bodyA.FootLoadNear : 0f, _bodyA != null ? _bodyA.TotalMass : 70f, Visible);
            UpdateGrfVector(_grfFarA, _bodyA != null ? _bodyA.FootFar : null, _bodyA != null ? _bodyA.FootLoadFar : 0f, _bodyA != null ? _bodyA.TotalMass : 70f, Visible);
            UpdateGrfVector(_grfNearB, _bodyB != null ? _bodyB.FootNear : null, _bodyB != null ? _bodyB.FootLoadNear : 0f, _bodyB != null ? _bodyB.TotalMass : 70f, Visible);
            UpdateGrfVector(_grfFarB, _bodyB != null ? _bodyB.FootFar : null, _bodyB != null ? _bodyB.FootLoadFar : 0f, _bodyB != null ? _bodyB.TotalMass : 70f, Visible);
            UpdateGripLine(_gripLineA, _bodyA, _bodyB, Visible);
            UpdateGripLine(_gripLineB, _bodyB, _bodyA, Visible);
        }

        /// Computes upward ground-reaction force vector (newtons) scaled by foot load and body mass.
        public static Vector2 ComputeGroundReactionVector(float footLoad01, float bodyMassKg)
        {
            float f = Mathf.Clamp01(footLoad01) * Mathf.Max(1f, bodyMassKg) * GRAVITY;
            return new Vector2(0f, f);
        }

        private LineRenderer CreateVectorLine(string goName, Color color)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 2;
            lr.startWidth = 0.032f;
            lr.endWidth = 0.014f;
            lr.useWorldSpace = true;
            lr.sharedMaterial = _lineMat;
            lr.startColor = color;
            lr.endColor = color;
            lr.sortingOrder = 26;
            lr.enabled = false;
            return lr;
        }

        private static void UpdateGrfVector(LineRenderer lr, Rigidbody2D foot, float load01, float massKg, bool show)
        {
            if (lr == null) return;
            bool active = show && foot != null && load01 > 0.05f;
            lr.enabled = active;
            if (!active) return;
            Vector2 force = ComputeGroundReactionVector(load01, massKg);
            float height = Mathf.Clamp(force.y / 850f, 0.08f, 0.95f);
            Vector2 p = foot.position;
            lr.SetPosition(0, new Vector3(p.x, p.y, -0.05f));
            lr.SetPosition(1, new Vector3(p.x, p.y + height, -0.05f));
        }

        private static void UpdateGripLine(LineRenderer lr, Agent_BipedBody attacker, Agent_BipedBody defender, bool show)
        {
            if (lr == null) return;
            bool holding = show && attacker != null && defender != null && defender.Torso != null
                && (attacker.IsHoldingBeltNear || attacker.IsHoldingBeltFar || attacker.IsHoldingArmGrip);
            lr.enabled = holding;
            if (!holding) return;
            Vector2 hand = attacker.IsHoldingBeltNear && attacker.ForearmNear != null
                ? attacker.ForearmNear.position
                : (attacker.ForearmFar != null ? attacker.ForearmFar.position : attacker.Torso.position);
            Vector2 target = defender.Torso.position;
            lr.SetPosition(0, new Vector3(hand.x, hand.y, -0.06f));
            lr.SetPosition(1, new Vector3(target.x, target.y, -0.06f));
        }

        /// Analytical 2-bone 2D IK solver returning the mid-joint (knee/elbow) world position.
        /// Pure math so both ceremony visuals and unit tests can invoke it directly.
        public static Vector2 SolveTwoBoneIK(Vector2 root, Vector2 target, float lenA, float lenB, float bendSign = 1f)
        {
            Vector2 toTarget = target - root;
            float dist = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(lenA - lenB) + 1e-4f, lenA + lenB - 1e-4f);
            Vector2 dir = toTarget.sqrMagnitude > 1e-8f ? toTarget.normalized : Vector2.down;

            float cosAngle = Mathf.Clamp((lenA * lenA + dist * dist - lenB * lenB) / (2f * lenA * dist), -1f, 1f);
            float sinAngle = Mathf.Sqrt(Mathf.Max(0f, 1f - cosAngle * cosAngle)) * (bendSign >= 0f ? 1f : -1f);
            Vector2 perp = new Vector2(-dir.y, dir.x);
            return root + dir * (lenA * cosAngle) + perp * (lenA * sinAngle);
        }

        /// Computes exact Center-of-Mass and Linear Inverted Pendulum Capture Point from a biped.
        public static BiomechSnapshot ComputeSnapshot(Agent_BipedBody body)
        {
            var snap = new BiomechSnapshot();
            if (body == null || body.Parts == null) return snap;

            float massSum = 0f;
            Vector2 posSum = Vector2.zero;
            Vector2 velSum = Vector2.zero;
            for (int i = 0; i < body.Parts.Length; i++)
            {
                Rigidbody2D rb = body.Parts[i];
                if (rb == null || !body.IsPartAttached(i)) continue;
                float m = rb.mass;
                massSum += m;
                posSum += rb.worldCenterOfMass * m;
                velSum += rb.linearVelocity * m;
            }

            if (massSum <= 1e-4f) return snap;

            snap.CenterOfMass = posSum / massSum;
            snap.ComVelocity = velSum / massSum;

            float groundY = body.FootNear != null ? body.FootNear.position.y : 0f;
            float h = Mathf.Max(0.25f, snap.CenterOfMass.y - groundY);
            float omega = Mathf.Sqrt(GRAVITY / h);
            snap.CapturePointX = snap.CenterOfMass.x + snap.ComVelocity.x / omega;

            float footAx = body.FootNear != null ? body.FootNear.position.x : snap.CenterOfMass.x;
            float footBx = body.FootFar != null ? body.FootFar.position.x : snap.CenterOfMass.x;
            snap.SupportCenterX = 0.5f * (footAx + footBx);
            float baseHalfWidth = 0.5f * Mathf.Abs(footAx - footBx) + 0.11f;
            snap.StabilityMargin = baseHalfWidth - Mathf.Abs(snap.CapturePointX - snap.SupportCenterX);

            float loadSum = 0f;
            int jc = body.Joints != null ? body.Joints.Length : 0;
            for (int j = 0; j < jc; j++) loadSum += body.JointLoad01(j);
            snap.MeanJointLoad01 = jc > 0 ? loadSum / jc : 0f;

            return snap;
        }

        private LineRenderer CreateOverlayLine(string goName, Color color)
        {
            var go = new GameObject(goName);
            go.transform.SetParent(transform, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.positionCount = 3;
            lr.startWidth = 0.045f;
            lr.endWidth = 0.045f;
            lr.useWorldSpace = true;
            lr.sharedMaterial = _lineMat;
            lr.startColor = color;
            lr.endColor = color;
            lr.sortingOrder = 25;
            lr.enabled = false;
            return lr;
        }

        private static void UpdateLine(LineRenderer lr, BiomechSnapshot snap, bool show)
        {
            if (lr == null) return;
            lr.enabled = show;
            if (!show) return;

            Color marginCol = snap.StabilityMargin > 0f
                ? new Color(0.28f, 0.92f, 0.65f, 0.85f)
                : new Color(0.95f, 0.22f, 0.25f, 0.95f);
            lr.startColor = marginCol;
            lr.endColor = marginCol;
            lr.SetPosition(0, new Vector3(snap.SupportCenterX, snap.CenterOfMass.y - 0.85f, -0.05f));
            lr.SetPosition(1, new Vector3(snap.CenterOfMass.x, snap.CenterOfMass.y, -0.05f));
            lr.SetPosition(2, new Vector3(snap.CapturePointX, snap.CenterOfMass.y - 0.85f, -0.05f));
        }

        private void OnDestroy()
        {
            if (_lineMat != null) Destroy(_lineMat);
        }
    }
}
