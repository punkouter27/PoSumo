using System;
using System.Text;
using UnityEngine;

namespace PoSumo
{
    /// Fixed-step ring-buffer fight recorder and Instant Replay engine (item #10).
    /// Captures all 14 body-part transforms and peak contact impulses at 50 Hz with zero per-step
    /// heap allocations. Supports compact JSON export and normalized timeline scrubbing (`0..1`)
    /// so spectators or diagnostics can replay every ring-out/knockout frame by frame.
    public sealed class Systems_ReplayRecorder : MonoBehaviour
    {
        public const int CAPACITY_FRAMES = 300; // 6 seconds at 50 Hz fixed step
        public const int PARTS_PER_FIGHTER = 14;

        public struct PartPose
        {
            public Vector2 Position;
            public float AngleDeg;
        }

        public struct ReplayFrame
        {
            public float SimTime;
            public PartPose[] SideA;
            public PartPose[] SideB;
            public Vector2 PeakContactPoint;
            public float PeakContactImpulse;
        }

        private readonly ReplayFrame[] _ring = new ReplayFrame[CAPACITY_FRAMES];
        private int _writeCursor;
        private int _count;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private Vector2 _pendingContactPt;
        private float _pendingContactImpulse;

        public int RecordedFrames => _count;
        public bool HasReplay => _count > 1;

        private bool _allocated;

        private void Awake() => EnsureAllocated();

        private void EnsureAllocated()
        {
            if (_allocated) return;
            _allocated = true;
            for (int i = 0; i < CAPACITY_FRAMES; i++)
            {
                _ring[i] = new ReplayFrame
                {
                    SideA = new PartPose[PARTS_PER_FIGHTER],
                    SideB = new PartPose[PARTS_PER_FIGHTER],
                };
            }
        }

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable() => Sensor_Impact.AnyImpact -= OnImpact;

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
                _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
            }
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (collision == null || collision.contactCount == 0) return;
            float impulse = Sensor_Impact.NormalImpulse(collision);
            if (impulse > _pendingContactImpulse)
            {
                _pendingContactImpulse = impulse;
                _pendingContactPt = collision.GetContact(0).point;
            }
        }

        private void FixedUpdate()
        {
            if (_manager != null && !_manager.RoundActive) return;
            CaptureFrame(Time.fixedTime, _bodyA, _bodyB);
        }

        public void Clear()
        {
            _writeCursor = 0;
            _count = 0;
            _pendingContactImpulse = 0f;
        }

        public void CaptureFrame(float simTime, Agent_BipedBody bodyA, Agent_BipedBody bodyB)
        {
            EnsureAllocated();
            ref ReplayFrame slot = ref _ring[_writeCursor];
            slot.SimTime = simTime;
            slot.PeakContactPoint = _pendingContactPt;
            slot.PeakContactImpulse = _pendingContactImpulse;
            _pendingContactImpulse = 0f;

            CopyParts(bodyA, slot.SideA);
            CopyParts(bodyB, slot.SideB);

            _writeCursor = (_writeCursor + 1) % CAPACITY_FRAMES;
            if (_count < CAPACITY_FRAMES) _count++;
        }

        /// Retrieves a recorded frame at normalized timeline position `t01` (0 = oldest, 1 = newest).
        public ReplayFrame SampleNormalized(float t01)
        {
            EnsureAllocated();
            if (_count == 0) return _ring[0];
            int idxFromOldest = Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(t01) * (_count - 1)), 0, _count - 1);
            int oldest = (_writeCursor - _count + CAPACITY_FRAMES) % CAPACITY_FRAMES;
            return _ring[(oldest + idxFromOldest) % CAPACITY_FRAMES];
        }

        /// Serializes the ring buffer into a compact JSON string for replay sharing or offline review.
        public string ExportJson(int stride = 2)
        {
            EnsureAllocated();
            int step = Mathf.Max(1, stride);
            var sb = new StringBuilder(2048);
            sb.Append("{\"schema\":\"posumo-replay/1\",\"frameCount\":");
            sb.Append(_count);
            sb.Append(",\"frames\":[");

            int oldest = (_writeCursor - _count + CAPACITY_FRAMES) % CAPACITY_FRAMES;
            bool first = true;
            for (int i = 0; i < _count; i += step)
            {
                ReplayFrame f = _ring[(oldest + i) % CAPACITY_FRAMES];
                if (!first) sb.Append(',');
                first = false;
                sb.Append("{\"t\":");
                sb.Append(f.SimTime.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(",\"ax\":");
                sb.Append(f.SideA[0].Position.x.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(",\"ay\":");
                sb.Append(f.SideA[0].Position.y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(",\"bx\":");
                sb.Append(f.SideB[0].Position.x.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(",\"by\":");
                sb.Append(f.SideB[0].Position.y.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append(",\"imp\":");
                sb.Append(f.PeakContactImpulse.ToString("F2", System.Globalization.CultureInfo.InvariantCulture));
                sb.Append('}');
            }
            sb.Append("]}");
            return sb.ToString();
        }

        private static void CopyParts(Agent_BipedBody body, PartPose[] dst)
        {
            if (body == null || body.Parts == null) return;
            int count = Mathf.Min(dst.Length, body.Parts.Length);
            for (int i = 0; i < count; i++)
            {
                Rigidbody2D rb = body.Parts[i];
                if (rb == null) continue;
                dst[i].Position = rb.position;
                dst[i].AngleDeg = rb.rotation;
            }
        }
    }
}
