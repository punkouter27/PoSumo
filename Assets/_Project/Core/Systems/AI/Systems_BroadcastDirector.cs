using Unity.Cinemachine;
using UnityEngine;

namespace PoSumo
{
    /// Automated Unity Cinemachine 3 Broadcast Director (item #3).
    /// Builds a `CinemachineTargetGroup` over both wrestlers, attaches a `CinemachineImpulseSource`
    /// driven by `Sensor_Impact.AnyImpact`, and applies subtle broadcast Dutch tilt near the
    /// ±ringHalfWidth danger edges while peacefully cooperating with `Systems_CameraFollow` and
    /// `Systems_TachiaiCeremony`. Presentation only.
    public sealed class Systems_BroadcastDirector : MonoBehaviour
    {
        public static bool Ready { get; private set; }

        [Tooltip("Maximum subtle camera roll (degrees) when a fighter is pushed onto the rim.")]
        [Range(0f, 6f)] public float maxEdgeDutchDegrees = 2.2f;
        [Tooltip("Impulse gain fed into CinemachineImpulseSource on heavy impacts.")]
        public float impulseGain = 0.35f;

        private Systems_GameMatchManager _manager;
        private CinemachineTargetGroup _targetGroup;
        private CinemachineCamera _broadcastCam;
        private CinemachineImpulseSource _impulseSource;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private float _currentDutch;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Ready = false;

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable()
        {
            Sensor_Impact.AnyImpact -= OnImpact;
            Ready = false;
        }

        private void Start()
        {
            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager == null)
            {
                enabled = false;
                return;
            }

            _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
            _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;

            var groupGo = new GameObject("CinemachineTargetGroup");
            groupGo.transform.SetParent(transform, false);
            _targetGroup = groupGo.AddComponent<CinemachineTargetGroup>();
            if (_bodyA != null && _bodyA.Torso != null)
            {
                _targetGroup.AddMember(_bodyA.Torso.transform, 1f, 1.1f);
            }
            if (_bodyB != null && _bodyB.Torso != null)
            {
                _targetGroup.AddMember(_bodyB.Torso.transform, 1f, 1.1f);
            }

            var vcamGo = new GameObject("CinemachineBroadcastCam");
            vcamGo.transform.SetParent(transform, false);
            _broadcastCam = vcamGo.AddComponent<CinemachineCamera>();
            _broadcastCam.Target.TrackingTarget = _targetGroup.Transform;
            _broadcastCam.Priority.Value = 5;
            _broadcastCam.Lens.OrthographicSize = 4.5f;
            // Keep disabled by default so Systems_CameraFollow remains authoritative unless promoted.
            _broadcastCam.enabled = false;

            _impulseSource = gameObject.AddComponent<CinemachineImpulseSource>();
            _impulseSource.ImpulseDefinition.ImpulseDuration = 0.22f;
            Ready = true;
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (_impulseSource == null || collision == null) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 4.5f) return;

            float mag = Mathf.InverseLerp(4.5f, 11f, speed) * impulseGain;
            Vector2 vel = collision.relativeVelocity.normalized;
            _impulseSource.GenerateImpulseWithVelocity(new Vector3(vel.x, vel.y, 0f) * mag);
        }

        private void LateUpdate()
        {
            Camera cam = Camera.main;
            if (cam == null || _manager == null || !_manager.RoundActive) return;

            float edgeTarget = 0f;
            float halfW = Mathf.Max(1.5f, _manager.ringHalfWidth);
            float centerX = _manager.transform.position.x;

            if (_bodyA != null && _bodyA.Torso != null && _bodyB != null && _bodyB.Torso != null)
            {
                float dA = _bodyA.Torso.position.x - centerX;
                float dB = _bodyB.Torso.position.x - centerX;
                float edgeDangerA = Mathf.InverseLerp(halfW - 0.9f, halfW, Mathf.Abs(dA)) * Mathf.Sign(dA);
                float edgeDangerB = Mathf.InverseLerp(halfW - 0.9f, halfW, Mathf.Abs(dB)) * Mathf.Sign(dB);
                float dominant = Mathf.Abs(edgeDangerA) >= Mathf.Abs(edgeDangerB) ? edgeDangerA : edgeDangerB;
                edgeTarget = -dominant * maxEdgeDutchDegrees;
            }

            _currentDutch = Mathf.Lerp(_currentDutch, edgeTarget, 1f - Mathf.Exp(-5f * Time.unscaledDeltaTime));
            Vector3 euler = cam.transform.localEulerAngles;
            euler.z = _currentDutch;
            cam.transform.localEulerAngles = euler;
        }
    }
}
