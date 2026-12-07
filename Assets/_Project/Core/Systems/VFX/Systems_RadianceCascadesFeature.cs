using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace PoSumo
{
    /// URP 2D Renderer Feature running the Radiance Cascades GI pass ("Lumen Lite", item #1).
    /// Installed on `Renderer2D.asset` by *PoSumo -> Install Rendering Features*.
    /// Records nothing unless `Systems_RadianceCascades2D.Active` is true.
    public sealed class Systems_RadianceCascadesFeature : ScriptableRendererFeature
    {
        private const string SHADER_NAME = "PoSumo/RadianceCascades2D";
        private RadiancePass _pass;

        public override void Create()
        {
            Shader shader = Shader.Find(SHADER_NAME) ?? Resources.Load<Shader>("Shaders/PoSumo_RadianceCascades2D");
            if (shader == null) return;
            _pass = new RadiancePass(shader);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (_pass == null || !Systems_RadianceCascades2D.Active) return;
            if (renderingData.cameraData.cameraType != CameraType.Game) return;
            renderer.EnqueuePass(_pass);
        }

        protected override void Dispose(bool disposing)
        {
            _pass?.Dispose();
            _pass = null;
        }

        private sealed class RadiancePass : ScriptableRenderPass
        {
            private readonly Material _material;

            private sealed class PassData
            {
                public TextureHandle Source;
                public Material Material;
                public int PassIndex;
            }

            public RadiancePass(Shader shader)
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
                _material = CoreUtils.CreateEngineMaterial(shader);
            }

            public void Dispose() => CoreUtils.Destroy(_material);

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                if (!resources.activeColorTexture.IsValid()) return;

                int divisor = Systems_RadianceCascades2D.UseQuarterResolution ? 4 : 2;
                RenderTextureDescriptor camDesc = cameraData.cameraTargetDescriptor;
                var desc = new TextureDesc(Mathf.Max(1, camDesc.width / divisor), Mathf.Max(1, camDesc.height / divisor))
                {
                    colorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                    clearBuffer = true,
                    clearColor = Color.black,
                    filterMode = FilterMode.Bilinear,
                    name = "PoSumo_RadianceCascades2D",
                };
                TextureHandle giTex = renderGraph.CreateTexture(desc);

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("PoSumo Radiance Gather", out PassData data))
                {
                    data.Source = resources.activeColorTexture;
                    data.Material = _material;
                    data.PassIndex = 0;
                    builder.UseTexture(data.Source);
                    builder.SetRenderAttachment(giTex, 0);
                    builder.SetRenderFunc((PassData pass, RasterGraphContext ctx) =>
                    {
                        Blitter.BlitTexture(ctx.cmd, pass.Source, new Vector4(1f, 1f, 0f, 0f), pass.Material, pass.PassIndex);
                    });
                }

                using (var builder = renderGraph.AddRasterRenderPass<PassData>("PoSumo Radiance Composite", out PassData data))
                {
                    data.Source = giTex;
                    data.Material = _material;
                    data.PassIndex = 1;
                    builder.UseTexture(data.Source);
                    builder.SetRenderAttachment(resources.activeColorTexture, 0);
                    builder.SetRenderFunc((PassData pass, RasterGraphContext ctx) =>
                    {
                        Blitter.BlitTexture(ctx.cmd, pass.Source, new Vector4(1f, 1f, 0f, 0f), pass.Material, pass.PassIndex);
                    });
                }
            }
        }
    }
}
