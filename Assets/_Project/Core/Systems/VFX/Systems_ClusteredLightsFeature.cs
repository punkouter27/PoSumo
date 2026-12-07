using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace PoSumo
{
    /// URP 2D Renderer Feature for the 32-light clustered multi-light pass ("MegaLights", item #2).
    public sealed class Systems_ClusteredLightsFeature : ScriptableRendererFeature
    {
        private const string SHADER_NAME = "PoSumo/ClusteredLights2D";
        private ClusteredLightsPass _pass;

        public override void Create()
        {
            Shader shader = Shader.Find(SHADER_NAME) ?? Resources.Load<Shader>("Shaders/PoSumo_ClusteredLights2D");
            if (shader == null) return;
            _pass = new ClusteredLightsPass(shader);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null || !Systems_ArenaMegaLights.Active || Systems_ArenaMegaLights.LastActiveLightCount <= 0) return;
            if (renderingData.cameraData.cameraType != CameraType.Game) return;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
        }

        private sealed class ClusteredLightsPass : ScriptableRenderPass
        {
            private readonly Material _material;

            private sealed class PassData
            {
                public TextureHandle ColorTarget;
                public Material Material;
            }

            public ClusteredLightsPass(Shader shader)
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                _material = CoreUtils.CreateEngineMaterial(shader);
            }

            public void Dispose() => CoreUtils.Destroy(_material);

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                if (!resources.activeColorTexture.IsValid()) return;

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("PoSumo MegaLights 2D", out PassData data))
                {
                    data.ColorTarget = resources.activeColorTexture;
                    data.Material = _material;
                    builder.SetRenderAttachment(data.ColorTarget, 0);
                    builder.SetRenderFunc((PassData pass, RasterGraphContext ctx) =>
                    {
                        Blitter.BlitTexture(ctx.cmd, new Vector4(1f, 1f, 0f, 0f), pass.Material, 0);
                    });
                }
            }
        }
    }
}
