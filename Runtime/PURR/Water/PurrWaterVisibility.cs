using System;
using System.Collections.Generic;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Water: whether a camera sees any of its water. The surfaces are culled against the view frustum only, so a lake
    /// behind a hill or a street cost its simulation, caustics and screen-space reflections in full. Every few frames one
    /// pixel of each 8x8 block of the camera's depth is followed to the water planes (PurrWaterSSPR.compute, Visible; another
    /// pixel each time) and the count of those that reach water is read back. After several counts of zero from about the
    /// same view the water is hidden: its patches are still drawn (the depth test rejects them), the rest is skipped. The
    /// first water pixel brings everything back, a frame or two late.
    /// </summary>
    static class PurrWaterVisibility
    {
        internal const int k_MaxSurfaces = 8;
        const int k_HiddenResults = 4;   // counts of zero in a row
        const int k_MaxAge = 12;         // frames since the last count
        const float k_MaxMove = 2f;      // metres and degrees since the last count's picture
        const float k_MaxTurn = 5f;

        static class Ids
        {
            public static readonly int Depth = Shader.PropertyToID("_PurrSSPRDepth");
            public static readonly int Size = Shader.PropertyToID("_PurrSSPRSize");
            public static readonly int InvViewProj = Shader.PropertyToID("_PurrSSPRInvViewProj");
            public static readonly int Camera = Shader.PropertyToID("_PurrWaterTestCamera");
            public static readonly int Bounds = Shader.PropertyToID("_PurrWaterTestBounds");
            public static readonly int Tops = Shader.PropertyToID("_PurrWaterTestTops");
            public static readonly int Count = Shader.PropertyToID("_PurrWaterTestCount");
        }

        struct View
        {
            public Vector3 position;
            public Quaternion rotation;
            public float fieldOfView, aspect;

            public View(Camera camera)
            {
                camera.transform.GetPositionAndRotation(out position, out rotation);
                fieldOfView = camera.fieldOfView;
                aspect = camera.aspect;
            }

            // (a narrower view of the same direction shows nothing new)
            public bool Near(in View v) => (position - v.position).sqrMagnitude < k_MaxMove * k_MaxMove && Quaternion.Angle(rotation, v.rotation) < k_MaxTurn &&
                fieldOfView < v.fieldOfView + k_MaxTurn && aspect < v.aspect * 1.05f;
        }

        sealed class State
        {
            public GraphicsBuffer count;
            public bool pending;
            public int tests, hiddenResults, resultFrame = -1, resultSurfaces, pendingSurfaces;
            public View resultView, pendingView;
            public Action<AsyncGPUReadbackRequest> callback;

            public void OnCount(AsyncGPUReadbackRequest request)
            {
                pending = false;
                if (request.hasError)
                    return;
                hiddenResults = request.GetData<uint>()[0] == 0 ? hiddenResults + 1 : 0;
                resultFrame = Time.frameCount;
                resultView = pendingView;
                resultSurfaces = pendingSurfaces;
            }
        }

        class PassData
        {
            public ComputeShader cs;
            public State state;
            public TextureHandle depth;
            public Vector4 size, camera;
            public Matrix4x4 invViewProj;
            public readonly Vector4[] bounds = new Vector4[k_MaxSurfaces], tops = new Vector4[k_MaxSurfaces];
        }

        /// <summary>A/B switch for tools: off, all the water in the frustum counts as visible.</summary>
        internal static bool enabled = true;

        /// <summary>The last camera's decision (tools and tests).</summary>
        internal static bool lastHidden { get; private set; }

        static readonly Dictionary<Camera, State> s_States = new Dictionary<Camera, State>();
        static readonly List<Camera> s_Dead = new List<Camera>();
        static readonly uint[] s_Zero = new uint[1];
        static readonly ProfilingSampler s_Sampler = new ProfilingSampler("PURR Water Visibility");

        // where the water of a surface can be: its world xz rectangle and its highest point
        static bool Extents(PurrWaterSurface s, out Vector4 bounds, out float top)
        {
            float wave = s.MaxWaveHeight(s.EvaluateSpectrum()) + PurrWaterDecalSystem.MaxDeformation(s);
            float margin = wave * PurrWaterConsts.k_Choppiness + 1f;
            top = s.waterLevel + wave + 0.1f;
            bounds = new Vector4(-1e9f, -1e9f, 1e9f, 1e9f);
            if (s.geometry == PurrWaterGeometry.Quad)
            {
                Vector2 right = s.Right() * (s.size.x * 0.5f), forward = s.Forward() * (s.size.y * 0.5f);
                Vector3 p = s.transform.position;
                float x = Mathf.Abs(right.x) + Mathf.Abs(forward.x) + margin, z = Mathf.Abs(right.y) + Mathf.Abs(forward.y) + margin;
                bounds = new Vector4(p.x - x, p.z - z, p.x + x, p.z + z);
            }
            else if (s.geometry == PurrWaterGeometry.CustomMesh)
            {
                if (s.customMesh == null)
                    return false;
                var b = PurrWaterSystem.WorldBounds(s.transform.localToWorldMatrix, s.customMesh.bounds);
                bounds = new Vector4(b.min.x - margin, b.min.z - margin, b.max.x + margin, b.max.z + margin);
                top = Mathf.Max(top, b.max.y + wave + 0.1f);
            }
            return true;
        }

        /// <summary>The camera can be tested: a perspective Game view, above every surface it may see.</summary>
        internal static bool Supported(in CameraData cameraData, List<PurrWaterSurface> viewed)
        {
            if (!enabled || viewed.Count == 0 || viewed.Count > k_MaxSurfaces || cameraData.cameraType != CameraType.Game || cameraData.xr.enabled ||
                cameraData.camera.orthographic || !SystemInfo.supportsAsyncGPUReadback || !SystemInfo.supportsComputeShaders)
                return false;
            float y = cameraData.camera.transform.position.y;
            foreach (var s in viewed)
                if (!Extents(s, out _, out float top) || y < top + cameraData.camera.nearClipPlane + 0.5f)
                    return false;
            return true;
        }

        /// <summary>The last counts found none of the camera's water, from about where it is now.</summary>
        internal static bool Hidden(Camera camera, int surfaces)
        {
            lastHidden = s_States.TryGetValue(camera, out var st) && st.hiddenResults >= k_HiddenResults && surfaces <= st.resultSurfaces &&
                Time.frameCount - st.resultFrame <= k_MaxAge && new View(camera).Near(st.resultView);
            return lastHidden;
        }

        /// <summary>Counts the visible water of this frame (none while a count is on its way back).</summary>
        internal static void Record(RenderGraph renderGraph, UniversalCameraData cameraData, TextureHandle depth, ComputeShader cs, List<PurrWaterSurface> viewed, int width, int height)
        {
            var camera = cameraData.camera;
            if (!s_States.TryGetValue(camera, out var st))
            {
                Prune();
                s_States[camera] = st = new State();
                st.callback = st.OnCount;
            }
            if (st.pending || cs == null)
                return;
            st.count ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4) { name = "PURR Water Visible" };
            if (Time.frameCount - st.resultFrame > k_MaxAge)
                st.hiddenResults = 0;
            st.pending = true;
            st.pendingView = new View(camera);
            st.pendingSurfaces = viewed.Count;
            int sample = st.tests++ * 19 & 63; // all 64 pixels of a block in turn, far apart
            using (var builder = renderGraph.AddUnsafePass<PassData>("PURR Water Visibility", out var d, s_Sampler))
            {
                d.cs = cs;
                d.state = st;
                d.depth = depth;
                d.size = new Vector4(width, height, 1f / width, 1f / height);
                Vector3 p = camera.transform.position;
                d.camera = new Vector4(p.x, p.y, p.z, 0f);
                d.invViewProj = (cameraData.GetGPUProjectionMatrix(true) * cameraData.GetViewMatrix()).inverse;
                for (int i = 0; i < viewed.Count; i++)
                {
                    Extents(viewed[i], out d.bounds[i], out float top);
                    d.tops[i] = new Vector4(top, viewed.Count, sample & 7, sample >> 3);
                }
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    int kernel = d.cs.FindKernel("Visible");
                    cmd.SetBufferData(d.state.count, s_Zero);
                    cmd.SetComputeVectorParam(d.cs, Ids.Size, d.size);
                    cmd.SetComputeVectorParam(d.cs, Ids.Camera, d.camera);
                    cmd.SetComputeVectorArrayParam(d.cs, Ids.Bounds, d.bounds);
                    cmd.SetComputeVectorArrayParam(d.cs, Ids.Tops, d.tops);
                    cmd.SetComputeMatrixParam(d.cs, Ids.InvViewProj, d.invViewProj);
                    cmd.SetComputeTextureParam(d.cs, kernel, Ids.Depth, d.depth);
                    cmd.SetComputeBufferParam(d.cs, kernel, Ids.Count, d.state.count);
                    cmd.DispatchCompute(d.cs, kernel, ((int)d.size.x + 63) / 64, ((int)d.size.y + 63) / 64, 1);
                    cmd.RequestAsyncReadback(d.state.count, d.state.callback);
                });
            }
        }

        static void Prune()
        {
            s_Dead.Clear();
            foreach (var pair in s_States)
                if (pair.Key == null)
                    s_Dead.Add(pair.Key);
            foreach (var camera in s_Dead)
            {
                s_States[camera].count?.Release();
                s_States.Remove(camera);
            }
        }

        internal static void Cleanup()
        {
            foreach (var st in s_States.Values)
                st.count?.Release();
            s_States.Clear();
            lastHidden = false;
        }
    }
}
