using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: a full-screen triangle with a material (HDRP's FullScreenCustomPass). The shader makes the triangle from
    /// SV_VertexID (URP's Fullscreen Shader Graph, or Blit.hlsl's Vert); _FadeValue is the volume's fade. Fetch Color Buffer
    /// copies the camera color first into _BlitTexture (scale-bias _BlitScaleBias) so the shader can read the frame it writes.
    /// </summary>
    [Serializable]
    public class PurrFullScreenCustomPass : PurrCustomPass
    {
        static readonly int s_FadeValueId = Shader.PropertyToID("_FadeValue");
        static readonly int s_BlitTextureId = Shader.PropertyToID("_BlitTexture");
        static readonly int s_BlitScaleBiasId = Shader.PropertyToID("_BlitScaleBias");

        /// <summary>The material drawn over the screen.</summary>
        public Material fullscreenPassMaterial;

        [SerializeField]
        int materialPassIndex = 0;

        /// <summary>The material's pass drawn (its first if not found).</summary>
        public string materialPassName = "";

        /// <summary>Copy the camera color into _BlitTexture before drawing (the shader reads the frame it writes over).</summary>
        public bool fetchColorBuffer;

        [NonSerialized] RTHandle m_ColorCopy;
        [NonSerialized] bool m_WarnedMsaa;

        protected override void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd)
        {
            if (string.IsNullOrEmpty(materialPassName) && fullscreenPassMaterial != null && materialPassIndex < fullscreenPassMaterial.passCount)
                materialPassName = fullscreenPassMaterial.GetPassName(materialPassIndex);
        }

        protected override void Execute(PurrCustomPassContext ctx)
        {
            if (fullscreenPassMaterial == null || fullscreenPassMaterial.passCount == 0)
                return;

            if (fetchColorBuffer && ctx.cameraColorBuffer != null && ctx.cameraColorBuffer.rt != null)
            {
                var source = ctx.cameraColorBuffer.rt;
                if (source.antiAliasing > 1)
                {
                    if (!m_WarnedMsaa)
                        Debug.LogWarning($"PURR Custom Pass '{name}': Fetch Color Buffer is not supported with MSAA before the resolve.");
                    m_WarnedMsaa = true;
                }
                else
                {
                    var desc = new RenderTextureDescriptor(source.width, source.height, source.graphicsFormat, GraphicsFormat.None)
                    {
                        msaaSamples = 1,
                        dimension = source.dimension,
                        volumeDepth = source.volumeDepth,
                    };
                    RenderingUtils.ReAllocateHandleIfNeeded(ref m_ColorCopy, desc, FilterMode.Bilinear, TextureWrapMode.Clamp, name: "_PurrCustomPassColorCopy");
                    Blitter.BlitCameraTexture(ctx.cmd, ctx.cameraColorBuffer, m_ColorCopy);
                    ctx.cmd.SetGlobalTexture(s_BlitTextureId, m_ColorCopy);
                    ctx.cmd.SetGlobalVector(s_BlitScaleBiasId, new Vector4(1f, 1f, 0f, 0f));
                    SetRenderTargetAuto(ctx.cmd);
                }
            }

            int passIndex = string.IsNullOrEmpty(materialPassName) ? materialPassIndex : fullscreenPassMaterial.FindPass(materialPassName);
            if (passIndex < 0 || passIndex >= fullscreenPassMaterial.passCount)
                passIndex = 0;
            fullscreenPassMaterial.SetFloat(s_FadeValueId, fadeValue);
            CoreUtils.DrawFullScreen(ctx.cmd, fullscreenPassMaterial, shaderPassId: passIndex);
        }

        protected override void Cleanup()
        {
            m_ColorCopy?.Release();
            m_ColorCopy = null;
        }

        public override IEnumerable<Material> RegisterMaterialForInspector() { yield return fullscreenPassMaterial; }
    }
}
