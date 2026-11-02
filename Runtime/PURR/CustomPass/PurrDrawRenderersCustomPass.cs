using System;
using System.Collections.Generic;
using UnityEngine.Rendering.RendererUtils;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass: draws the camera's visible renderers of layers into the pass's target, optionally with an override
    /// material or shader and depth / stencil states (HDRP's DrawRenderersCustomPass). Forward draws URP's UniversalForward,
    /// UniversalForwardOnly and SRPDefaultUnlit passes, Depth Prepass URP's DepthOnly; _FadeValue is set on the override material.
    /// Only renderers the camera culled are drawn (layers outside the camera's culling mask are not).
    /// </summary>
    [Serializable]
    public class PurrDrawRenderersCustomPass : PurrCustomPass
    {
        static readonly int s_FadeValueId = Shader.PropertyToID("_FadeValue");

        /// <summary>The shader passes drawn.</summary>
        public enum ShaderPass
        {
            /// <summary>URP's DepthOnly pass.</summary>
            DepthPrepass = 1,
            /// <summary>URP's forward passes (UniversalForward, UniversalForwardOnly, SRPDefaultUnlit).</summary>
            Forward = 0,
        }

        /// <summary>What replaces the renderers' materials.</summary>
        public enum OverrideMaterialMode
        {
            /// <summary>The renderers' own materials.</summary>
            None,
            /// <summary>A material.</summary>
            Material,
            /// <summary>A shader (with each renderer's material properties).</summary>
            Shader,
        }

        [SerializeField] internal bool filterFoldout;
        [SerializeField] internal bool rendererFoldout;

        /// <summary>The render queues drawn.</summary>
        public RenderQueueType renderQueueType = RenderQueueType.AllOpaque;
        /// <summary>The layers drawn.</summary>
        public LayerMask layerMask = 1;
        /// <summary>How the renderers are sorted.</summary>
        public SortingCriteria sortingCriteria = SortingCriteria.CommonOpaque;

        /// <summary>What replaces the renderers' materials.</summary>
        public OverrideMaterialMode overrideMode = OverrideMaterialMode.Material;
        /// <summary>The override material (mode Material).</summary>
        public Material overrideMaterial;
        [SerializeField] int overrideMaterialPassIndex = 0;
        /// <summary>The override material's pass (its first if empty or not found).</summary>
        public string overrideMaterialPassName = "";
        /// <summary>The override shader (mode Shader).</summary>
        public Shader overrideShader;
        [SerializeField] int overrideShaderPassIndex = 0;
        /// <summary>The override shader's pass (its first if empty or not found).</summary>
        public string overrideShaderPassName = "";

        /// <summary>Overrides the depth test and write.</summary>
        public bool overrideDepthState;
        /// <summary>The depth test (overrideDepthState).</summary>
        public CompareFunction depthCompareFunction = CompareFunction.LessEqual;
        /// <summary>The depth write (overrideDepthState).</summary>
        public bool depthWrite = true;

        /// <summary>Overrides the stencil state.</summary>
        public bool overrideStencil;
        /// <summary>Stencil reference.</summary>
        public int stencilReferenceValue = 0;
        /// <summary>Stencil write mask.</summary>
        public int stencilWriteMask = 255;
        /// <summary>Stencil read mask.</summary>
        public int stencilReadMask = 255;
        /// <summary>Stencil test.</summary>
        public CompareFunction stencilCompareFunction = CompareFunction.Always;
        /// <summary>Stencil operation when the stencil and depth tests pass.</summary>
        public StencilOp stencilPassOperation;
        /// <summary>Stencil operation when the stencil test fails.</summary>
        public StencilOp stencilFailOperation;
        /// <summary>Stencil operation when the depth test fails.</summary>
        public StencilOp stencilDepthFailOperation;

        /// <summary>The shader passes drawn.</summary>
        public ShaderPass shaderPass = ShaderPass.Forward;

        [NonSerialized] Material m_OverrideShaderMaterial;

        protected override void Execute(PurrCustomPassContext ctx)
        {
            var shaderTags = shaderPass == ShaderPass.DepthPrepass ? PurrCustomPassUtils.depthTags : PurrCustomPassUtils.litForwardTags;

            var mask = overrideDepthState ? RenderStateMask.Depth : RenderStateMask.Nothing;
            if (overrideDepthState && !depthWrite)
                mask |= RenderStateMask.Stencil; // HDRP: the stencil off where the depth is tested but not written
            if (overrideStencil)
                mask |= RenderStateMask.Stencil;
            var stateBlock = new RenderStateBlock(mask)
            {
                depthState = new DepthState(depthWrite, depthCompareFunction),
                stencilState = new StencilState(overrideStencil, (byte)stencilReadMask, (byte)stencilWriteMask, stencilCompareFunction,
                    stencilPassOperation, stencilFailOperation, stencilDepthFailOperation),
                stencilReference = overrideStencil ? stencilReferenceValue : 0,
            };

            Material material = null;
            Shader shader = null;
            int materialPass = 0, shaderPassIndex = 0;
            if (overrideMode == OverrideMaterialMode.Material && overrideMaterial != null)
            {
                material = overrideMaterial;
                materialPass = FindPass(overrideMaterial, overrideMaterialPassName, overrideMaterialPassIndex);
                overrideMaterial.SetFloat(s_FadeValueId, fadeValue);
            }
            else if (overrideMode == OverrideMaterialMode.Shader && overrideShader != null)
            {
                shader = overrideShader;
                if (m_OverrideShaderMaterial == null || m_OverrideShaderMaterial.shader != overrideShader)
                {
                    CoreUtils.Destroy(m_OverrideShaderMaterial);
                    m_OverrideShaderMaterial = CoreUtils.CreateEngineMaterial(overrideShader);
                }
                shaderPassIndex = FindPass(m_OverrideShaderMaterial, overrideShaderPassName, overrideShaderPassIndex);
            }

            var desc = new RendererListDesc(shaderTags, ctx.cullingResults, ctx.camera)
            {
                rendererConfiguration = PurrCustomPassUtils.DefaultPerObjectData,
                renderQueueRange = GetRenderQueueRange(renderQueueType),
                sortingCriteria = sortingCriteria,
                excludeObjectMotionVectors = false,
                overrideMaterial = material,
                overrideMaterialPassIndex = materialPass,
                overrideShader = shader,
                overrideShaderPassIndex = shaderPassIndex,
                stateBlock = stateBlock,
                layerMask = layerMask,
            };
            PurrCustomPassUtils.DrawRendererList(ctx, desc);
        }

        static int FindPass(Material material, string passName, int fallback)
        {
            int index = string.IsNullOrEmpty(passName) ? fallback : material.FindPass(passName);
            return index >= 0 && index < material.passCount ? index : 0;
        }

        protected override void Cleanup()
        {
            CoreUtils.Destroy(m_OverrideShaderMaterial);
            m_OverrideShaderMaterial = null;
        }

        public override IEnumerable<Material> RegisterMaterialForInspector() { yield return overrideMaterial; }
    }
}
