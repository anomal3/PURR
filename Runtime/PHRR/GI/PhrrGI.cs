namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PHRR (P3): dynamic diffuse global illumination from probes updated with inline ray queries against PHRR's ray
    /// tracing scene (<see cref="PhrrRtScene"/>: VGeo's proxies, MeshRenderers). This part: diagnostics and a debug view
    /// of the traced scene; the probes are in PhrrGI.Probes.cs.
    /// </summary>
    public static partial class PhrrGI
    {
        static ComputeShader s_DebugShader;

        /// <summary>Inline ray tracing available (DX12 and a GPU with DXR 1.1).</summary>
        public static bool Supported => PhrrRtScene.Supported;

        /// <summary>Instances in the last built ray tracing scene (diagnostics).</summary>
        public static int InstanceCount => PhrrRtScene.Stats.instances;

        /// <summary>Milliseconds the last ray tracing scene build took on the CPU.</summary>
        public static double LastBuildMs => PhrrRtScene.LastBuildMs;

        /// <summary>
        /// Debug / tests: one ray per pixel from `camera` against the ray tracing scene - the hit's albedo lit by the sun
        /// (shadow ray) and a flat ambient term (back faces of single-sided surfaces magenta). The caller releases the
        /// returned texture.
        /// </summary>
        public static RenderTexture DebugRender(Camera camera, int width, int height, Vector3 towardsSun, Color sun, float ambient, int albedoMip = 0)
        {
            if (!PhrrRtScene.Prepare())
                return null;
            if (s_DebugShader == null)
                s_DebugShader = Resources.Load<ComputeShader>("PhrrRt/PhrrRtDebug");
            if (s_DebugShader == null)
                return null;
            var rt = new RenderTexture(width, height, 0, RenderTextureFormat.ARGBHalf) { enableRandomWrite = true, name = "PHRR RT debug" };
            rt.Create();
            var proj = GL.GetGPUProjectionMatrix(camera.projectionMatrix, false);
            int k = s_DebugShader.FindKernel("CameraRays");
            var cmd = new CommandBuffer { name = "PHRR RT debug" };
            PhrrRtScene.Bind(cmd, s_DebugShader, k);
            cmd.SetComputeTextureParam(s_DebugShader, k, "_PhrrRtDebugOut", rt);
            cmd.SetComputeMatrixParam(s_DebugShader, "_PhrrRtInvViewProj", (proj * camera.worldToCameraMatrix).inverse);
            cmd.SetComputeVectorParam(s_DebugShader, "_PhrrRtCameraPos", camera.transform.position);
            cmd.SetComputeVectorParam(s_DebugShader, "_PhrrRtSunDir", towardsSun.normalized);
            cmd.SetComputeVectorParam(s_DebugShader, "_PhrrRtSunColor", new Vector4(sun.r, sun.g, sun.b, ambient));
            cmd.SetComputeIntParams(s_DebugShader, "_PhrrRtDebugSize", width, height, albedoMip, 0);
            cmd.DispatchCompute(s_DebugShader, k, (width + 7) / 8, (height + 7) / 8, 1);
            Graphics.ExecuteCommandBuffer(cmd);
            cmd.Release();
            return rt;
        }
    }
}
