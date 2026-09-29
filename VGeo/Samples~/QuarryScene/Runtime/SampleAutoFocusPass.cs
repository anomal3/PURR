#if VGEO_SAMPLE_CINEMACHINE
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Samples.QuarryScene
{
    /// <summary>
    /// Auto focus of the cinematic mode: Cinemachine's focus compute shader (depth votes in a disk around the screen
    /// centre, after the depth prepass) with its result read back asynchronously, a couple of frames late. Cinemachine's
    /// own auto focus reads the result buffer with a synchronous ComputeBuffer.GetData inside its readback callback: the
    /// CPU waited for the GPU every frame (Bistro fly-in in the editor: 26 ms per frame instead of 15).
    /// </summary>
    sealed class SampleAutoFocusPass : CustomPass
    {
        public ComputeShader shader;
        public Camera targetCamera;
        public float radius = 0.02f, tolerance = 0.02f, stickiness = 0.4f;
        public float current = 10f;     // the damped focus distance (the votes' default bucket)
        public float computed = -1f;    // the last distance read back (-1: none yet)

        // FocusDistanceParams of the compute shader
        struct Params
        {
            public uint voteBias;
            public float depthTolerance, sampleRadius, x, y, defaultFocus;
        }

        readonly Params[] m_Params = new Params[1];
        ComputeBuffer m_ParamsBuffer, m_Output;

        protected override void Setup(ScriptableRenderContext renderContext, CommandBuffer cmd)
        {
            m_ParamsBuffer = new ComputeBuffer(1, 24);
            m_Output = new ComputeBuffer(1, 4);
        }

        protected override void Cleanup()
        {
            m_ParamsBuffer?.Release();
            m_ParamsBuffer = null;
            m_Output?.Release();
            m_Output = null;
        }

        protected override void Execute(CustomPassContext ctx)
        {
            if (shader == null || targetCamera == null || ctx.hdCamera.camera != targetCamera || m_Output == null)
                return;
            m_Params[0] = new Params
            {
                voteBias = (uint)Mathf.RoundToInt(stickiness * 15f),
                depthTolerance = tolerance,
                sampleRadius = radius,
                defaultFocus = current,
            };
            ctx.cmd.SetBufferData(m_ParamsBuffer, m_Params);
            ctx.cmd.SetComputeBufferParam(shader, 0, "_FocusDistanceParams", m_ParamsBuffer);
            ctx.cmd.SetComputeBufferParam(shader, 0, "_FocusDistanceOutput", m_Output);
            ctx.cmd.DispatchCompute(shader, 0, 1, 1, 1);
            // the readback copies the buffer at this point of the frame: the next frame may reuse it
            ctx.cmd.RequestAsyncReadback(m_Output, request =>
            {
                if (!request.hasError)
                    computed = request.GetData<float>()[0];
            });
        }
    }
}
#endif
