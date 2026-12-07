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
