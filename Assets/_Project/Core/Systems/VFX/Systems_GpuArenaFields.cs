using UnityEngine;

namespace PoSumo
{
    /// Drives the GPU 2D persistent clay heightfield and advected fluid haze field (item #6).
    /// Stamps carved heel trenches and slam craters into a ping-pong clay RenderTexture that
    /// persists across bouts, and injects fighter torso velocity into a 2D arena dust/haze field.
    /// Presentation only; zero physics or brain impact.
    public sealed class Systems_GpuArenaFields : MonoBehaviour
    {
        private static readonly int StampRectId = Shader.PropertyToID("_StampRect");
        private static readonly int StampMetaId = Shader.PropertyToID("_StampMeta");
        private static readonly int FluidStepId = Shader.PropertyToID("_FluidStep");
        private static readonly int ImpulseAId = Shader.PropertyToID("_ImpulseA");
        private static readonly int ImpulseBId = Shader.PropertyToID("_ImpulseB");
        private Vector4 _pendingFluidBurst;

        private RenderTexture _clayA, _clayB;
        private RenderTexture _fluidA, _fluidB;
        private Material _clayMat;
        private Material _fluidMat;
        private MeshRenderer _clayQuad;
        private MeshRenderer _hazeQuad;
        private ParticleSystem _gritParticles;

        private Systems_GameMatchManager _manager;
        private Agent_BipedBody _bodyA;
        private Agent_BipedBody _bodyB;
        private float _arenaCenterX;
        private float _groundY;
        private float _halfWidth = 4.0f;

        private void OnEnable() => Sensor_Impact.AnyImpact += OnImpact;

        private void OnDisable() => Sensor_Impact.AnyImpact -= OnImpact;

        private void Start()
        {
            Shader clayShader = Shader.Find("PoSumo/ClayField") ?? Resources.Load<Shader>("Shaders/PoSumo_ClayField");
            Shader fluidShader = Shader.Find("PoSumo/ArenaFluidHaze") ?? Resources.Load<Shader>("Shaders/PoSumo_ArenaFluidHaze");
            if (clayShader == null || fluidShader == null)
            {
                enabled = false;
                return;
            }

            _manager = FindAnyObjectByType<Systems_GameMatchManager>();
            if (_manager != null)
            {
                _bodyA = _manager.wrestlerA != null ? _manager.wrestlerA.GetComponent<Agent_BipedBody>() : null;
                _bodyB = _manager.wrestlerB != null ? _manager.wrestlerB.GetComponent<Agent_BipedBody>() : null;
                _arenaCenterX = _manager.transform.position.x;
                _groundY = _manager.wrestlerA != null ? _manager.wrestlerA.arenaGroundY : _manager.transform.position.y;
                _halfWidth = Mathf.Max(2f, _manager.ringHalfWidth);
            }

            _clayA = CreateRT(256, 32, "PoSumo_ClayFieldA");
            _clayB = CreateRT(256, 32, "PoSumo_ClayFieldB");
            _fluidA = CreateRT(128, 64, "PoSumo_FluidHazeA");
            _fluidB = CreateRT(128, 64, "PoSumo_FluidHazeB");

            ClearRT(_clayA, Color.black);
            ClearRT(_fluidA, new Color(0.5f, 0.5f, 0f, 1f));

            _clayMat = new Material(clayShader);
            _fluidMat = new Material(fluidShader);

            _clayQuad = CreateQuad("GpuClayHeightfield", new Vector3(_arenaCenterX, _groundY + 0.14f, 0f),
                new Vector3(_halfWidth * 2f, 0.42f, 1f), _clayMat, -3);
            _hazeQuad = CreateQuad("GpuFluidHaze", new Vector3(_arenaCenterX, _groundY + 2.1f, 0f),
                new Vector3(_halfWidth * 2.4f, 4.2f, 1f), _fluidMat, 6);
            BuildGritParticles();
        }

        private void BuildGritParticles()
        {
            var go = new GameObject("ClayGritParticles");
            go.transform.SetParent(transform, false);
            _gritParticles = go.AddComponent<ParticleSystem>();
            var main = _gritParticles.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.18f, 0.34f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(0.45f, 1.35f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.015f, 0.030f);
            main.startColor = new Color(0.56f, 0.43f, 0.29f, 0.52f);
            main.gravityModifier = 0.85f;
            main.maxParticles = 40;
            var emission = _gritParticles.emission;
            emission.enabled = false;
            var rend = go.GetComponent<ParticleSystemRenderer>();
            Shader sh = Shader.Find("Sprites/Default");
            if (sh != null) rend.sharedMaterial = new Material(sh);
            rend.sortingOrder = -2;
        }

        private void EmitGrit(Vector2 worldPos, int count)
        {
            if (_gritParticles == null) return;
            _gritParticles.transform.position = new Vector3(worldPos.x, worldPos.y + 0.04f, -0.02f);
            _gritParticles.Emit(count);
        }

        private void OnImpact(Sensor_Impact reporter, Collision2D collision)
        {
            if (_clayMat == null || collision == null || collision.contactCount == 0) return;
            float speed = collision.relativeVelocity.magnitude;
            if (speed < 2.2f) return;

            Vector2 pt = collision.GetContact(0).point;
            if (Mathf.Abs(pt.y - _groundY) > 0.6f) return;
            float u = Mathf.InverseLerp(_arenaCenterX - _halfWidth, _arenaCenterX + _halfWidth, pt.x);
            StampClay(u, 0.5f, 0.028f, 0.42f, Mathf.Clamp01(speed / 9f) * 0.45f);
            if (speed > 3.0f) EmitGrit(pt, 6);
            if (speed > 3.5f)
            {
                float fu = Mathf.InverseLerp(_arenaCenterX - _halfWidth * 1.2f, _arenaCenterX + _halfWidth * 1.2f, pt.x);
                float fv = Mathf.InverseLerp(_groundY, _groundY + 4.2f, pt.y);
                Vector2 dir = collision.GetContact(0).normal * Mathf.Clamp(speed * 0.14f, 0.25f, 1.0f);
                _pendingFluidBurst = new Vector4(fu, fv, dir.x, Mathf.Abs(dir.y) + 0.35f);
            }
        }

        private void LateUpdate()
        {
            if (_fluidMat == null || _clayMat == null) return;

            // Stamp subtle foot trenches when loaded feet slide.
            StampFoot(_bodyA);
            StampFoot(_bodyB);

            // Advect 2D arena dust/haze field driven by both fighters' velocities + impact bursts.
            Vector4 impA = ComputeFluidImpulse(_bodyA);
            Vector4 impB = ComputeFluidImpulse(_bodyB);
            if (_pendingFluidBurst.z != 0f || _pendingFluidBurst.w != 0f)
            {
                impB = _pendingFluidBurst;
                _pendingFluidBurst = Vector4.zero;
            }
            _fluidMat.SetVector(FluidStepId, new Vector4(Mathf.Min(0.05f, Time.deltaTime), 0.94f, 0.968f, 0.22f));
            _fluidMat.SetVector(ImpulseAId, impA);
            _fluidMat.SetVector(ImpulseBId, impB);
            Graphics.Blit(_fluidA, _fluidB, _fluidMat, 1);
            (_fluidA, _fluidB) = (_fluidB, _fluidA);

            if (_clayQuad != null) _clayQuad.sharedMaterial.mainTexture = _clayA;
            if (_hazeQuad != null) _hazeQuad.sharedMaterial.mainTexture = _fluidA;
        }

        private void StampFoot(Agent_BipedBody body)
        {
            if (body == null) return;
            if (body.FootDownNear && body.FootNear != null && Mathf.Abs(body.FootNear.linearVelocity.x) > 0.5f)
            {
                float u = Mathf.InverseLerp(_arenaCenterX - _halfWidth, _arenaCenterX + _halfWidth, body.FootNear.position.x);
                StampClay(u, 0.45f, 0.014f, 0.25f, 0.08f * Mathf.Clamp01(body.FootLoadNear));
                if (body.FootLoadNear > 0.35f && Mathf.Abs(body.FootNear.linearVelocity.x) > 1.2f)
                {
                    EmitGrit(body.FootNear.position, 2);
                }
            }
            if (body.FootDownFar && body.FootFar != null && Mathf.Abs(body.FootFar.linearVelocity.x) > 0.5f)
            {
                float u = Mathf.InverseLerp(_arenaCenterX - _halfWidth, _arenaCenterX + _halfWidth, body.FootFar.position.x);
                StampClay(u, 0.62f, 0.014f, 0.25f, 0.08f * Mathf.Clamp01(body.FootLoadFar));
                if (body.FootLoadFar > 0.35f && Mathf.Abs(body.FootFar.linearVelocity.x) > 1.2f)
                {
                    EmitGrit(body.FootFar.position, 2);
                }
            }
        }

        private void StampClay(float u, float v, float rx, float ry, float depth)
        {
            _clayMat.SetVector(StampRectId, new Vector4(u, v, rx, ry));
            _clayMat.SetVector(StampMetaId, new Vector4(depth, 0.9995f, 0f, 0f));
            Graphics.Blit(_clayA, _clayB, _clayMat, 1);
            (_clayA, _clayB) = (_clayB, _clayA);
        }

        private Vector4 ComputeFluidImpulse(Agent_BipedBody body)
        {
            if (body == null || body.Torso == null) return new Vector4(-10f, -10f, 0f, 0f);
            Vector2 p = body.Torso.position;
            Vector2 v = body.Torso.linearVelocity;
            float u = Mathf.InverseLerp(_arenaCenterX - _halfWidth * 1.2f, _arenaCenterX + _halfWidth * 1.2f, p.x);
            float vv = Mathf.InverseLerp(_groundY, _groundY + 4.2f, p.y);
            return new Vector4(u, vv, Mathf.Clamp(v.x * 0.25f, -1f, 1f), Mathf.Clamp(v.y * 0.25f, -1f, 1f));
        }

        private static RenderTexture CreateRT(int w, int h, string rtName)
        {
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32)
            {
                name = rtName,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            rt.Create();
            return rt;
        }

        private static void ClearRT(RenderTexture rt, Color color)
        {
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, color);
            RenderTexture.active = prev;
        }

        private MeshRenderer CreateQuad(string goName, Vector3 pos, Vector3 scale, Material baseMat, int sortingOrder)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = goName;
            Collider col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.SetParent(transform, false);
            go.transform.position = pos;
            go.transform.localScale = scale;

            var mr = go.GetComponent<MeshRenderer>();
            var displayMat = new Material(baseMat);
            // Render/Display pass is Pass 1 on both shaders; assign dedicated display material.
            mr.sharedMaterial = displayMat;
            mr.sortingOrder = sortingOrder;
            return mr;
        }

        private void OnDestroy()
        {
            if (_clayA != null) _clayA.Release();
            if (_clayB != null) _clayB.Release();
            if (_fluidA != null) _fluidA.Release();
            if (_fluidB != null) _fluidB.Release();
            if (_clayMat != null) Destroy(_clayMat);
            if (_fluidMat != null) Destroy(_fluidMat);
        }
    }
}
