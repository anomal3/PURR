using System.Collections.Generic;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR's exposure per camera (<see cref="PurrExposure"/>): the EV100 a camera renders with, the pre-exposure of
    /// the lights (<see cref="lightScale"/>, read where URP builds its light constants) and of ambient, reflections,
    /// sky and emission (the global _PurrExposureParams, ShaderLibrary/PURR/PurrExposure.hlsl). Automatic mode measures
    /// the frame's luminance histogram before post-processing (PurrExposure.compute) and reads the average back
    /// asynchronously: the adaptation runs on the CPU from a measurement 1-3 frames old (it is slow anyway), so the
    /// lights can be pre-exposed on the CPU. Reflection probe and preview cameras render in physical units, unexposed.
    /// </summary>
    public static class PurrExposureSystem
    {
        /// <summary>URP's light colors x this while a camera renders: exposure / pi with PURR exposure (URP's BRDF folds
        /// pi into the light: a light in lux or candela needs it back out), 1 without.</summary>
        public static float lightScale { get; private set; } = 1f;

        /// <summary>The EV100 the current camera renders with (NaN: no PURR exposure).</summary>
        public static float currentEV { get; private set; } = float.NaN;

        const int k_Bins = 128;
        const float k_MinEV = -12f, k_MaxEV = 20f;

        sealed class State
        {
            public float ev = float.NaN;
            public float measured = float.NaN;
            public bool pending, settled;
            public GraphicsBuffer histogram, result;
            public int lastFrame = -1;
        }

        static readonly Dictionary<Camera, State> s_States = new Dictionary<Camera, State>();
        static readonly int k_Params = Shader.PropertyToID("_PurrExposureParams");
        static readonly int k_Source = Shader.PropertyToID("_PurrExposureSource");
        static readonly int k_Histogram = Shader.PropertyToID("_PurrExposureHistogram");
        static readonly int k_Result = Shader.PropertyToID("_PurrExposureResult");
        static readonly int k_Measure = Shader.PropertyToID("_PurrExposureMeasure");
        static ComputeShader s_Compute;
        static State s_Current;
        static float s_CurrentMultiplier = 1f;
        static Vector2 s_Percentages;

        /// <summary>The exposure multiplier of the camera being rendered (1: no PURR exposure, or a reflection camera).</summary>
        internal static float CurrentMultiplier => s_CurrentMultiplier;

        /// <summary>The EV100 a camera last rendered with (NaN: none yet, or no PURR exposure).</summary>
        public static float LastEV(Camera camera) => camera != null && s_States.TryGetValue(camera, out var s) ? s.ev : float.NaN;

        /// <summary>A camera cut: the camera's automatic exposure starts over (takes its next measurement as it is).</summary>
        public static void ResetCamera(Camera camera)
        {
            if (camera != null && s_States.TryGetValue(camera, out var s))
            {
                s.settled = false;
                s.measured = float.NaN;
                s.ev = float.NaN;
            }
        }

        /// <summary>EV100 to the exposure multiplier (HDRP's ConvertEV100ToExposure).</summary>
        public static float EV100ToExposure(float ev100) => 1f / (1.2f * Mathf.Pow(2f, ev100));

        /// <summary>
        /// The loaded scenes are lit in physical units: a global volume (or the default volume profiles) has PURR Exposure on.
        /// For light baking, which runs outside of any camera.
        /// </summary>
        internal static bool PhysicalUnits()
        {
            static bool Has(VolumeProfile profile) =>
                profile != null && profile.TryGet<PurrExposure>(out var e) && e.active && e.IsActive();

            var defaults = VolumeManager.instance;
            if (defaults.isInitialized && (Has(defaults.globalDefaultProfile) || Has(defaults.qualityDefaultProfile)))
                return true;
            foreach (var volume in Object.FindObjectsByType<Volume>())
                if (volume.isActiveAndEnabled && volume.isGlobal && volume.weight > 0f && Has(volume.HasInstantiatedProfile() ? volume.profile : volume.sharedProfile))
                    return true;
            return false;
        }

        internal static void BeginCamera(CommandBuffer cmd, Camera camera)
        {
            s_Current = null;
            var exposure = VolumeManager.instance.stack?.GetComponent<PurrExposure>();
            if (exposure == null || !exposure.IsActive() || camera == null)
            {
                SetInactive(cmd);
                return;
            }

            float ev;
            if (camera.cameraType == CameraType.Reflection || camera.cameraType == CameraType.Preview)
            {
                // probes hold physical units; the camera that samples them exposes them
                lightScale = 1f / Mathf.PI;
                currentEV = float.NaN;
                s_CurrentMultiplier = 1f;
                cmd.SetGlobalVector(k_Params, new Vector4(1f, 1f, 1f, 0f));
                return;
            }

            if (!s_States.TryGetValue(camera, out var state))
                s_States[camera] = state = new State();
            if (exposure.mode.value == PurrExposureMode.Fixed)
                ev = exposure.fixedExposure.value - exposure.compensation.value;
            else
            {
                float target = float.IsNaN(state.measured)
                    ? exposure.fixedExposure.value
                    : Mathf.Clamp(state.measured, exposure.limitMin.value, exposure.limitMax.value);
                target -= exposure.compensation.value;
                if (!state.settled)
                {
                    // the first measurement is taken as it is (no fade in from the starting guess)
                    ev = target;
                    state.settled = !float.IsNaN(state.measured);
                }
                else if (state.lastFrame == Time.frameCount)
                    ev = state.ev;
                else
                {
                    // HDRP's adaptation: towards the target, faster from dark to bright
                    float dt = Mathf.Clamp(Application.isPlaying ? Time.deltaTime : Time.unscaledDeltaTime, 0f, 0.5f);
                    float diff = target - state.ev;
                    float speed = diff > 0f ? exposure.adaptationSpeedDarkToLight.value : exposure.adaptationSpeedLightToDark.value;
                    ev = state.ev + diff * (1f - Mathf.Exp(-dt * speed));
                }
                s_Current = state;
                s_Percentages = exposure.histogramPercentages.value;
            }
            state.ev = ev;
            state.lastFrame = Time.frameCount;

            float multiplier = EV100ToExposure(ev);
            s_CurrentMultiplier = multiplier;
            lightScale = multiplier / Mathf.PI;
            currentEV = ev;
            cmd.SetGlobalVector(k_Params, new Vector4(multiplier, 1f / multiplier, 1f, ev));
        }

        internal static void EndCamera(CommandBuffer cmd)
        {
            SetInactive(cmd);
            s_Current = null;
        }

        static void SetInactive(CommandBuffer cmd)
        {
            lightScale = 1f;
            currentEV = float.NaN;
            s_CurrentMultiplier = 1f;
            cmd.SetGlobalVector(k_Params, new Vector4(1f, 1f, 0f, 0f));
        }

        class MeasureData
        {
            public TextureHandle source;
            public GraphicsBuffer histogram, result;
            public ComputeShader compute;
            public Vector4 measure;
            public State state;
        }

        /// <summary>Automatic exposure: the luminance histogram of the camera's color before post-processing.</summary>
        internal static void RecordMeasurePass(RenderGraph renderGraph, TextureHandle color)
        {
            var state = s_Current;
            if (state == null || !color.IsValid())
                return;
            if (s_Compute == null)
                s_Compute = Resources.Load<ComputeShader>("PurrExposure");
            if (s_Compute == null)
                return;
            state.histogram ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_Bins, sizeof(uint));
            state.result ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4, sizeof(float));

            using (var builder = renderGraph.AddUnsafePass<MeasureData>("PURR Exposure Histogram", out var data))
            {
                data.source = color;
                data.histogram = state.histogram;
                data.result = state.result;
                data.compute = s_Compute;
                // x: 1 / the multiplier the frame was rendered with (back to physical luminance), y, z: the histogram's
                // averaged range (0..1), w: unused
                data.measure = new Vector4(1f / s_CurrentMultiplier, s_Percentages.x * 0.01f, s_Percentages.y * 0.01f, 0f);
                data.state = state;
                builder.UseTexture(color, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((MeasureData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.compute;
                    int clear = cs.FindKernel("KClear"), hist = cs.FindKernel("KHistogram"), reduce = cs.FindKernel("KReduce");
                    cmd.SetComputeVectorParam(cs, k_Measure, d.measure);
                    cmd.SetComputeBufferParam(cs, clear, k_Histogram, d.histogram);
                    cmd.DispatchCompute(cs, clear, 1, 1, 1);
                    cmd.SetComputeTextureParam(cs, hist, k_Source, d.source);
                    cmd.SetComputeBufferParam(cs, hist, k_Histogram, d.histogram);
                    // every 4th pixel in x and y: 16 x 16 groups over the source / 4
                    RTHandle rt = d.source;
                    int w = rt != null && rt.rt != null ? rt.rt.width : Screen.width, h = rt != null && rt.rt != null ? rt.rt.height : Screen.height;
                    cmd.DispatchCompute(cs, hist, Mathf.Max(1, (w / 4 + 15) / 16), Mathf.Max(1, (h / 4 + 15) / 16), 1);
                    cmd.SetComputeBufferParam(cs, reduce, k_Histogram, d.histogram);
                    cmd.SetComputeBufferParam(cs, reduce, k_Result, d.result);
                    cmd.DispatchCompute(cs, reduce, 1, 1, 1);
                    if (!d.state.pending)
                    {
                        d.state.pending = true;
                        var s = d.state;
                        cmd.RequestAsyncReadback(d.result, request =>
                        {
                            s.pending = false;
                            if (request.hasError)
                                return;
                            var values = request.GetData<float>();
                            if (values.Length > 1 && values[1] > 0f)
                                s.measured = values[0];
                        });
                    }
                });
            }
        }

        /// <summary>Releases the cameras' buffers (pipeline disposed, script reload).</summary>
        public static void Cleanup()
        {
            foreach (var s in s_States.Values)
            {
                s.histogram?.Release();
                s.result?.Release();
            }
            s_States.Clear();
            s_Current = null;
            lightScale = 1f;
        }

        /// <summary>Forgets cameras that are gone.</summary>
        internal static void Prune()
        {
            List<Camera> gone = null;
            foreach (var kv in s_States)
                if (kv.Key == null)
                    (gone ??= new List<Camera>()).Add(kv.Key);
            if (gone == null)
                return;
            foreach (var c in gone)
            {
                var s = s_States[c];
                s.histogram?.Release();
                s.result?.Release();
                s_States.Remove(c);
            }
        }
    }
}
