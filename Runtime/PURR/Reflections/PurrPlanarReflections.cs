using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: the planar reflection probes' captures (see <see cref="PurrPlanarReflectionProbe"/>). Before a Game / Scene view
    /// base camera renders (UniversalRenderPipeline's camera loop, as HDRP renders its probes before the viewer - never inside
    /// another camera's rendering), the nearest probe whose influence box it sees is captured by a hidden mirrored camera
    /// (CameraType.Reflection: physical units, no post-processing, no PURR screen passes) into that viewer's own HDR texture;
    /// its mips are generated for rough surfaces; the shaders' globals (ShaderLibrary/PURR/PurrPlanar.hlsl) are set for the
    /// viewer and switched off again after it.
    /// </summary>
    public static class PurrPlanarReflections
    {
        internal static class Ids
        {
            public static readonly int Texture = Shader.PropertyToID("_PurrPlanarTexture");
            public static readonly int VP = Shader.PropertyToID("_PurrPlanarVP");
            public static readonly int WorldToBox = Shader.PropertyToID("_PurrPlanarWorldToBox");
            public static readonly int Box = Shader.PropertyToID("_PurrPlanarBox");
            public static readonly int Params = Shader.PropertyToID("_PurrPlanarParams");
            public static readonly int Source = Shader.PropertyToID("_PurrPlanarSource");
            public static readonly int Target = Shader.PropertyToID("_PurrPlanarTarget");
            public static readonly int FilterSize = Shader.PropertyToID("_PurrPlanarFilterSize");
            public static readonly int SourceMip = Shader.PropertyToID("_PurrPlanarSourceMip");
            public static readonly int Temp = Shader.PropertyToID("_PurrPlanarFilterTemp");
        }

        static ComputeShader s_Filter;

        sealed class Capture
        {
            public Camera camera;
            public RenderTexture texture;
            public int lastFrame;
            // the image in the texture (frameInterval: kept for some frames)
            public PurrPlanarReflectionProbe probe;
            public int renderedFrame, renderRequest;
            public Matrix4x4 vp;
            public Vector4 plane;
            public Quaternion rotation;
            public Vector3 position;
        }

        static readonly Dictionary<Camera, Capture> s_Captures = new Dictionary<Camera, Capture>();
        static readonly List<Camera> s_Stale = new List<Camera>();
        static readonly Plane[] s_FrustumPlanes = new Plane[6];
        static bool s_Rendering, s_Shadowless;
        static PurrPlanarReflectionProbe s_Current; // of the viewer that renders now

        /// <summary>Whether a camera is one of the probes' hidden mirrored cameras.</summary>
        public static bool IsCaptureCamera(Camera camera) => s_Rendering && camera != null && camera.cameraType == CameraType.Reflection && camera.name == k_CameraName;

        const string k_CameraName = "PURR Planar Reflection";

        /// <summary>The capture of a probe without <see cref="PurrPlanarReflectionProbe.renderShadows"/>.</summary>
        internal static bool IsShadowlessCapture(Camera camera) => s_Shadowless && IsCaptureCamera(camera);

        /// <summary>Whether the rendering viewer's mirror shows all of a horizontal surface at this height (water: no screen-space reflections needed).</summary>
        internal static bool Covers(float height, Camera viewer)
        {
            var p = s_Current;
            if (p == null || p.weight < 1f || p.transform.up.y < 0.9999f || Mathf.Abs(p.transform.position.y - height) > 0.05f)
                return false;
            // the box reaches as far as the viewer sees
            var d = viewer.transform.position - p.transform.position;
            float far = viewer.farClipPlane + p.blendDistance;
            float x = 0.5f * p.influenceSize.x - Mathf.Abs(Vector3.Dot(d, p.transform.right)), z = 0.5f * p.influenceSize.z - Mathf.Abs(Vector3.Dot(d, p.transform.forward));
            return Mathf.Min(x, z) >= far && 0.5f * p.influenceSize.y - p.blendDistance > 1f;
        }

        // the last image still serves: rendered a moment ago, from about here, and the view is inside its margin
        static bool Reusable(Capture c, PurrPlanarReflectionProbe probe, Camera viewer)
        {
            if (probe.frameInterval <= 1 || c.probe != probe || c.renderRequest != probe.renderRequest || c.plane != probe.plane)
                return false;
            int age = Time.frameCount - c.renderedFrame;
            if (age < 0 || age >= probe.frameInterval)
                return false;
            float halfFov = 0.5f * viewer.fieldOfView;
            float margin = Mathf.Atan(Mathf.Tan(halfFov * Mathf.Deg2Rad) * probe.fieldOfViewScale) * Mathf.Rad2Deg - halfFov;
            float height = Mathf.Abs(Vector3.Dot(viewer.transform.position - probe.transform.position, probe.transform.up));
            return Quaternion.Angle(c.rotation, viewer.transform.rotation) <= 0.7f * margin &&
                   Vector3.Distance(c.position, viewer.transform.position) <= Mathf.Max(0.25f, 0.25f * height);
        }

        /// <summary>Most recent capture of a viewing camera (tools, debugging); null without one.</summary>
        public static RenderTexture CaptureOf(Camera viewer) => viewer != null && s_Captures.TryGetValue(viewer, out var c) ? c.texture : null;

        // the probe this camera sees: the nearest whose box is in its frustum, with the camera on the mirror's front side
        static PurrPlanarReflectionProbe Pick(Camera viewer)
        {
            var probes = PurrPlanarReflectionProbe.s_Active;
            if (probes.Count == 0)
                return null;
            GeometryUtility.CalculateFrustumPlanes(viewer, s_FrustumPlanes);
            var eye = viewer.transform.position;
            PurrPlanarReflectionProbe best = null;
            float bestDistance = float.MaxValue;
            foreach (var p in probes)
            {
                if (p == null || !p.isActiveAndEnabled || p.weight <= 0f)
                    continue;
                if (Vector3.Dot(p.transform.up, eye - p.transform.position) <= 0f)
                    continue;
                if ((viewer.cullingMask & (1 << p.gameObject.layer)) == 0)
                    continue;
                var bounds = p.worldBounds;
                if (!GeometryUtility.TestPlanesAABB(s_FrustumPlanes, bounds))
                    continue;
                float d = bounds.SqrDistance(eye);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = p;
                }
            }
            return best;
        }

        static Capture CaptureFor(Camera viewer, int width, int height)
        {
            if (!s_Captures.TryGetValue(viewer, out var c))
            {
                var go = new GameObject(k_CameraName) { hideFlags = HideFlags.HideAndDontSave };
                c = new Capture { camera = go.AddComponent<Camera>() };
                c.camera.enabled = false;
                c.camera.cameraType = CameraType.Reflection;
                s_Captures.Add(viewer, c);
            }
            if (c.texture == null || c.texture.width != width || c.texture.height != height)
            {
                if (c.texture != null)
                    c.texture.Release();
                c.texture = new RenderTexture(width, height, 32, GraphicsFormat.R16G16B16A16_SFloat)
                {
                    name = "PURR Planar Reflection",
                    useMipMap = true,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                };
                c.texture.Create();
                c.probe = null;
            }
            return c;
        }

        // captures the viewer's probe and sets the globals for its rendering (none: the planar lookup off)
        internal static void RenderFor(ScriptableRenderContext context, Camera viewer)
        {
            Prune();
            var cmd = CommandBufferPool.Get("PURR Planar Reflection Globals");
            cmd.SetGlobalVector(Ids.Params, Vector4.zero);
            s_Current = null;
            var probe = s_Rendering || !PurrRenderFeatures.Current.planarReflections || viewer.cameraType == CameraType.Reflection ||
                        viewer.cameraType == CameraType.Preview || viewer.orthographic || viewer.stereoEnabled ? null : Pick(viewer);
            if (probe == null)
            {
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
                return;
            }

            int height = Mathf.Clamp(Mathf.RoundToInt(viewer.pixelHeight * probe.resolutionScale), 16, probe.maxResolution);
            int width = Mathf.Max(16, Mathf.RoundToInt(height * viewer.aspect));
            var capture = CaptureFor(viewer, width, height);
            capture.lastFrame = Time.frameCount;
            s_Current = probe;
            if (Reusable(capture, probe, viewer))
            {
                SetGlobals(cmd, capture, probe);
                context.ExecuteCommandBuffer(cmd);
                CommandBufferPool.Release(cmd);
                return;
            }
            var cam = capture.camera;

            // the mirrored camera: the viewer's view times the plane's reflection (HDRP's ApplyMirroredReferenceTransform),
            // its projection with the near plane on the mirror (oblique, HDRP's ApplyObliqueNearClipPlane)
            var plane = probe.plane;
            var reflection = ReflectionMatrix(plane);
            var eye = viewer.transform.position;
            cam.CopyFrom(viewer);
            cam.cameraType = CameraType.Reflection;
            cam.targetTexture = capture.texture;
            cam.cullingMask = probe.cullingMask & viewer.cullingMask;
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.useOcclusionCulling = false;
            cam.allowMSAA = false;
            cam.allowHDR = true;
            cam.allowDynamicResolution = false;
            if (probe.farClipPlane > 0f)
                cam.farClipPlane = probe.farClipPlane;
            var mirroredEye = reflection.MultiplyPoint(eye);
            var mirroredForward = reflection.MultiplyVector(viewer.transform.forward);
            var mirroredUp = reflection.MultiplyVector(viewer.transform.up);
            cam.transform.SetPositionAndRotation(mirroredEye, Quaternion.LookRotation(mirroredForward, mirroredUp));
            cam.worldToCameraMatrix = viewer.worldToCameraMatrix * reflection;
            var projection = viewer.nonJitteredProjectionMatrix;
            float scale = 1f / Mathf.Max(1f, probe.fieldOfViewScale); // around the view axis
            projection.SetRow(0, projection.GetRow(0) * scale);
            projection.SetRow(1, projection.GetRow(1) * scale);
            cam.projectionMatrix = projection;
            var n = new Vector3(plane.x, plane.y, plane.z);
            var clipPoint = probe.transform.position + n * probe.clipPlaneOffset;
            var view = cam.worldToCameraMatrix;
            var cn = view.MultiplyVector(n).normalized;
            var cp = view.MultiplyPoint(clipPoint);
            cam.projectionMatrix = cam.CalculateObliqueMatrix(new Vector4(cn.x, cn.y, cn.z, -Vector3.Dot(cp, cn)));

            // the capture: the mirrored winding inverted, the planar lookup off inside it (no feedback)
            context.ExecuteCommandBuffer(cmd);
            cmd.Clear();
            cmd.SetInvertCulling(true);
            context.ExecuteCommandBuffer(cmd);
            cmd.Clear();
            s_Rendering = true;
            s_Shadowless = !probe.renderShadows;
            float lodBias = QualitySettings.lodBias;
            int maximumLod = QualitySettings.maximumLODLevel;
            bool simpler = probe.lodBias != 1f;
            if (simpler)
                QualitySettings.SetLODSettings(lodBias * probe.lodBias, maximumLod, false);
            try
            {
                UniversalRenderPipeline.RenderPlanarCapture(context, cam);
            }
            finally
            {
                if (simpler)
                    QualitySettings.SetLODSettings(lodBias, maximumLod, false);
                s_Rendering = s_Shadowless = false;
            }
            cmd.SetInvertCulling(false);
            Filter(cmd, capture.texture);

            capture.vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            capture.probe = probe;
            capture.plane = plane;
            capture.rotation = viewer.transform.rotation;
            capture.position = eye;
            capture.renderedFrame = Time.frameCount;
            capture.renderRequest = probe.renderRequest;
            SetGlobals(cmd, capture, probe);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        // the viewer's globals: world -> the capture's clip space (OpenGL convention: the texture's uv), the box
        static void SetGlobals(CommandBuffer cmd, Capture capture, PurrPlanarReflectionProbe probe)
        {
            var boxToWorld = Matrix4x4.TRS(probe.transform.position, probe.transform.rotation, Vector3.one);
            cmd.SetGlobalTexture(Ids.Texture, capture.texture);
            cmd.SetGlobalMatrix(Ids.VP, capture.vp);
            cmd.SetGlobalMatrix(Ids.WorldToBox, boxToWorld.inverse);
            cmd.SetGlobalVector(Ids.Box, new Vector4(0.5f * probe.influenceSize.x, 0.5f * probe.influenceSize.y, 0.5f * probe.influenceSize.z, capture.texture.mipmapCount - 1));
            cmd.SetGlobalVector(Ids.Params, new Vector4(probe.weight, Mathf.Max(probe.blendDistance, 1e-4f), probe.roughReflections ? 1f : 0f, probe.reflectedDistance));
        }

        /// <summary>The planar lookup off after a viewer rendered (cameras without a probe, other render paths).</summary>
        internal static void EndFor(ScriptableRenderContext context)
        {
            s_Current = null;
            var cmd = CommandBufferPool.Get("PURR Planar Reflection Off");
            cmd.SetGlobalVector(Ids.Params, Vector4.zero);
            context.ExecuteCommandBuffer(cmd);
            CommandBufferPool.Release(cmd);
        }

        // the mip chain: each mip the 13-tap downsample of the previous (PurrPlanarFilter.compute) through a temporary of its
        // size, copied in (the capture cannot be read and written at once); box mips without compute shaders
        static void Filter(CommandBuffer cmd, RenderTexture texture)
        {
            if (s_Filter == null && SystemInfo.supportsComputeShaders)
                s_Filter = Resources.Load<ComputeShader>("PurrPlanarFilter");
            if (s_Filter == null)
            {
                cmd.GenerateMips(texture);
                return;
            }
            int kernel = 0;
            for (int mip = 1; mip < texture.mipmapCount; mip++)
            {
                int w = Mathf.Max(1, texture.width >> mip), h = Mathf.Max(1, texture.height >> mip);
                int sw = Mathf.Max(1, texture.width >> (mip - 1)), sh = Mathf.Max(1, texture.height >> (mip - 1));
                var desc = new RenderTextureDescriptor(w, h, texture.graphicsFormat, 0) { enableRandomWrite = true };
                cmd.GetTemporaryRT(Ids.Temp, desc);
                cmd.SetComputeTextureParam(s_Filter, kernel, Ids.Source, texture);
                cmd.SetComputeTextureParam(s_Filter, kernel, Ids.Target, Ids.Temp);
                cmd.SetComputeVectorParam(s_Filter, Ids.FilterSize, new Vector4(w, h, 1f / sw, 1f / sh));
                cmd.SetComputeFloatParam(s_Filter, Ids.SourceMip, mip - 1);
                cmd.DispatchCompute(s_Filter, kernel, (w + 7) / 8, (h + 7) / 8, 1);
                cmd.CopyTexture(Ids.Temp, 0, 0, texture, 0, mip);
                cmd.ReleaseTemporaryRT(Ids.Temp);
            }
        }

        // HDRP's GeometryUtils.CalculateReflectionMatrix
        static Matrix4x4 ReflectionMatrix(Vector4 p)
        {
            var m = Matrix4x4.identity;
            m.m00 = 1f - 2f * p.x * p.x; m.m01 = -2f * p.x * p.y; m.m02 = -2f * p.x * p.z; m.m03 = -2f * p.x * p.w;
            m.m10 = -2f * p.y * p.x; m.m11 = 1f - 2f * p.y * p.y; m.m12 = -2f * p.y * p.z; m.m13 = -2f * p.y * p.w;
            m.m20 = -2f * p.z * p.x; m.m21 = -2f * p.z * p.y; m.m22 = 1f - 2f * p.z * p.z; m.m23 = -2f * p.z * p.w;
            m.m30 = 0f; m.m31 = 0f; m.m32 = 0f; m.m33 = 1f;
            return m;
        }

        // captures of viewers gone or unused for a while
        static void Prune()
        {
            s_Stale.Clear();
            foreach (var kv in s_Captures)
                if (kv.Key == null || Time.frameCount - kv.Value.lastFrame > 300)
                    s_Stale.Add(kv.Key);
            foreach (var key in s_Stale)
            {
                var c = s_Captures[key];
                if (c.texture != null)
                {
                    c.texture.Release();
                    CoreUtils.Destroy(c.texture);
                }
                if (c.camera != null)
                    CoreUtils.Destroy(c.camera.gameObject);
                s_Captures.Remove(key);
            }
        }
    }
}
