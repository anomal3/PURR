using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: path tracing (PurrPathTracing volume; Shaders/PURR/Resources/PurrPathTracing.compute) and the accumulation of frames
    /// for path tracing and for recording (PurrRecording; PurrAccumulation.compute). First in the post-processing chain: the
    /// path tracer's sample replaces the camera's colour, the accumulation averages it (or the rasterized frame of a recording's
    /// sub-frame) into a running sum per camera, and the average goes on through the post-processing - depth of field, bloom
    /// and exposure see the converged image.
    /// </summary>
    internal sealed class PurrPathTracingPass : PostProcessPass
    {
        static readonly ProfilingSampler s_TraceSampler = new ProfilingSampler("PURR Path Tracing");
        static readonly ProfilingSampler s_AccumulateSampler = new ProfilingSampler("PURR Accumulation");

        static class Ids
        {
            public static readonly int Output = Shader.PropertyToID("_PurrPtOutput");
            public static readonly int InvViewProj = Shader.PropertyToID("_PurrPtInvViewProj");
            public static readonly int CameraPos = Shader.PropertyToID("_PurrPtCameraPos");
            public static readonly int SunDir = Shader.PropertyToID("_PurrPtSunDir");
            public static readonly int SunRadiance = Shader.PropertyToID("_PurrPtSunRadiance");
            public static readonly int SkyParams = Shader.PropertyToID("_PurrPtSkyParams");
            public static readonly int SkyHdr = Shader.PropertyToID("_PurrPtSkyHdr");
            public static readonly int SkyCube = Shader.PropertyToID("_PurrPtSkyCube");
            public static readonly int Ambient = Shader.PropertyToID("_PurrPtAmbient");
            public static readonly int Source = Shader.PropertyToID("_PurrAccSource");
            public static readonly int History = Shader.PropertyToID("_PurrAccHistory");
            public static readonly int Sum = Shader.PropertyToID("_PurrAccSum");
            public static readonly int AccOutput = Shader.PropertyToID("_PurrAccOutput");
            public static readonly int AccParams = Shader.PropertyToID("_PurrAccParams");
        }

        const int k_AmbientCount = 7; // SH9 packed into 7 float4 (PurrGI.PackAmbientProbe)

        // running sums of the accumulation (float: a few hundred frames of HDR colour), two per camera (ping-pong)
        sealed class History
        {
            public RTHandle a, b;
            public bool aIsCurrent;
            public int width, height;

            public void Release()
            {
                a?.Release();
                b?.Release();
                a = b = null;
            }
        }

        static readonly Dictionary<Camera, History> s_Histories = new Dictionary<Camera, History>();
        static readonly List<Camera> s_Dead = new List<Camera>();

        ComputeShader m_Trace, m_Accumulate;
        int m_KTrace, m_KAccumulate;
        GraphicsBuffer m_Ambient;

        sealed class TraceData
        {
            public ComputeShader cs;
            public int kernel, width, height, sample, nee;
            public Vector4 parameters, sunDir, sunRadiance, skyParams, skyHdr, cameraPos;
            public Matrix4x4 invViewProj;
            public Texture sky;
            public GraphicsBuffer ambient;
            public Vector4[] ambientValues;
            public TextureHandle output;
        }

        sealed class AccumulateData
        {
            public ComputeShader cs;
            public int kernel, width, height;
            public Vector4 parameters;
            public TextureHandle source, historyPrev, historyCurr, output;
        }

        public PurrPathTracingPass()
        {
            renderPassEvent = RenderPassEvent.BeforeRenderingPostProcessing;
            profilingSampler = s_TraceSampler;
        }

        public override void Dispose()
        {
            m_Trace = null;
            m_Accumulate = null;
            m_Ambient?.Release();
            m_Ambient = null;
            foreach (var h in s_Histories.Values)
                h.Release();
            s_Histories.Clear();
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            var cameraData = frameData.Get<UniversalCameraData>();
            var resourceData = frameData.Get<UniversalResourceData>();
            var lightData = frameData.Get<UniversalLightData>();
            var camera = cameraData.camera;
            if (camera == null || cameraData.cameraType != CameraType.Game || cameraData.xr.enabled || !SystemInfo.supportsComputeShaders)
                return;

            var settings = volumeStack.GetComponent<PurrPathTracing>();
            bool trace = settings != null && settings.IsActive() && PurrRenderFeatures.Current.pathTracing && PurrRtScene.Supported;
            if (trace)
            {
                PurrRtScene.Request();
                trace = PurrRtScene.Ready && LoadTrace();
            }
            bool recording = PurrRecording.isRecording;
            if (!trace && !recording)
                return;
            if (!LoadAccumulate())
                return;

            int w = cameraData.cameraTargetDescriptor.width, h = cameraData.cameraTargetDescriptor.height;
            var history = HistoryFor(camera, w, h, out bool fresh);
            if (fresh)
                PurrRecording.ResetCamera(camera);

            ulong key = trace ? ViewKey(camera, lightData) : 0UL;
            if (!PurrRecording.NextFrame(camera, trace, trace ? settings.maximumSamples.value : 1, key, out var frame))
                return;

            var source = resourceData.cameraColor;
            if (trace && !frame.hold && frame.weight > 0f)
                source = RecordTrace(renderGraph, cameraData, resourceData, settings, camera, lightData, frame, w, h);

            var output = RandomWriteTarget(renderGraph, resourceData.cameraColor, "PURR Accumulated Colour");
            var historyPrev = renderGraph.ImportTexture(history.aIsCurrent ? history.a : history.b);
            var historyCurr = renderGraph.ImportTexture(history.aIsCurrent ? history.b : history.a);
            history.aIsCurrent = !history.aIsCurrent;

            // weight, total with this frame, keep: sum = keep x previous sum + weight x colour; the output is sum / total
            var parameters = new Vector4(frame.weight, frame.total, frame.keep ? 1f : 0f, 0f);
            using (var builder = renderGraph.AddUnsafePass<AccumulateData>("PURR Accumulation", out var data, s_AccumulateSampler))
            {
                data.cs = m_Accumulate;
                data.kernel = m_KAccumulate;
                data.width = w;
                data.height = h;
                data.parameters = parameters;
                data.source = source;
                data.historyPrev = historyPrev;
                data.historyCurr = historyCurr;
                data.output = output;
                builder.UseTexture(source, AccessFlags.Read);
                builder.UseTexture(historyPrev, AccessFlags.Read);
                builder.UseTexture(historyCurr, AccessFlags.Write);
                builder.UseTexture(output, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (AccumulateData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Source, d.source);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.History, d.historyPrev);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.Sum, d.historyCurr);
                    cmd.SetComputeTextureParam(d.cs, d.kernel, Ids.AccOutput, d.output);
                    cmd.SetComputeVectorParam(d.cs, Ids.AccParams, d.parameters);
                    cmd.SetComputeIntParams(d.cs, "_PurrAccSize", d.width, d.height, 0, 0);
                    cmd.DispatchCompute(d.cs, d.kernel, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                });
            }
            resourceData.cameraColor = output;
        }

        // the path tracer's sample of this frame (the camera's colour is replaced by it): a new target
        TextureHandle RecordTrace(RenderGraph renderGraph, UniversalCameraData cameraData, UniversalResourceData resourceData, PurrPathTracing settings,
            Camera camera, UniversalLightData lightData, PurrRecording.Frame frame, int w, int h)
        {
            var output = RandomWriteTarget(renderGraph, resourceData.cameraColor, "PURR Path Tracing Sample");

            PurrGI.SunParameters(out var sunDir, out var sunRadiance);
            sunRadiance.w = 0f;
            var skyCube = PurrSky.Texture;
            var skyHdr = PurrSky.HDRDecodeValues;
            var projection = GL.GetGPUProjectionMatrix(camera.projectionMatrix, true);
            var data = new TraceData
            {
                cs = m_Trace,
                kernel = m_KTrace,
                width = w,
                height = h,
                sample = frame.iteration,
                nee = settings.skyImportanceSampling.value == PurrSkyImportanceSamplingMode.On ? 1 : 0,
                // x: most bounces, y: Russian roulette from, z: indirect cap, w: sun sampling
                parameters = new Vector4(settings.maximumDepth.value, settings.minimumDepth.value, settings.maximumIntensity.value,
                    settings.skyImportanceSampling.value == PurrSkyImportanceSamplingMode.On ? 1f : 0f),
                sunDir = sunDir,
                sunRadiance = sunRadiance,
                skyParams = new Vector4(0f, 1f, 0f, 0f),
                skyHdr = skyHdr,
                cameraPos = camera.transform.position,
                invViewProj = (projection * camera.worldToCameraMatrix).inverse,
                sky = skyCube,
                // (a copy: PackAmbientProbe returns PURR GI's shared array, filled again by its own passes)
                ambientValues = (Vector4[])PurrGI.PackAmbientProbe(RenderSettings.ambientProbe).Clone(),
                output = output,
            };
            if (m_Ambient == null)
                m_Ambient = new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_AmbientCount, 16) { name = "PURR path tracing ambient" };
            data.ambient = m_Ambient;

            using (var builder = renderGraph.AddUnsafePass<TraceData>("PURR Path Tracing", out var pass, s_TraceSampler))
            {
                pass.cs = data.cs;
                pass.kernel = data.kernel;
                pass.width = data.width;
                pass.height = data.height;
                pass.sample = data.sample;
                pass.nee = data.nee;
                pass.parameters = data.parameters;
                pass.sunDir = data.sunDir;
                pass.sunRadiance = data.sunRadiance;
                pass.skyParams = data.skyParams;
                pass.skyHdr = data.skyHdr;
                pass.cameraPos = data.cameraPos;
                pass.invViewProj = data.invViewProj;
                pass.sky = data.sky;
                pass.ambient = data.ambient;
                pass.ambientValues = data.ambientValues;
                pass.output = data.output;
                builder.UseTexture(output, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (TraceData d, UnsafeGraphContext ctx) =>
                {
                    var cmd = CommandBufferHelpers.GetNativeCommandBuffer(ctx.cmd);
                    var cs = d.cs;
                    PurrRtScene.Bind(cmd, cs, d.kernel);
                    PurrRtLights.Update(cmd, d.cameraPos, true);
                    PurrRtLights.Bind(cmd, cs, d.kernel);
                    cmd.SetBufferData(d.ambient, d.ambientValues);
                    cmd.SetComputeBufferParam(cs, d.kernel, Ids.Ambient, d.ambient);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.SkyCube, d.sky);
                    cmd.SetComputeTextureParam(cs, d.kernel, Ids.Output, d.output);
                    cmd.SetComputeMatrixParam(cs, Ids.InvViewProj, d.invViewProj);
                    cmd.SetComputeVectorParam(cs, Ids.CameraPos, d.cameraPos);
                    cmd.SetComputeVectorParam(cs, Ids.SunDir, d.sunDir);
                    cmd.SetComputeVectorParam(cs, Ids.SunRadiance, d.sunRadiance);
                    cmd.SetComputeVectorParam(cs, Ids.SkyParams, d.skyParams);
                    cmd.SetComputeVectorParam(cs, Ids.SkyHdr, d.skyHdr);
                    cmd.SetComputeVectorParam(cs, "_PurrPtParams", d.parameters);
                    cmd.SetComputeIntParams(cs, "_PurrPtSize", d.width, d.height, d.sample, d.nee);
                    cmd.DispatchCompute(cs, d.kernel, (d.width + 7) / 8, (d.height + 7) / 8, 1);
                });
            }
            return output;
        }

        bool LoadTrace()
        {
            if (m_Trace == null)
            {
                m_Trace = Resources.Load<ComputeShader>("PurrPathTracing");
                if (m_Trace == null)
                    return false;
                m_KTrace = m_Trace.FindKernel("Trace");
            }
            return true;
        }

        bool LoadAccumulate()
        {
            if (m_Accumulate == null)
            {
                m_Accumulate = Resources.Load<ComputeShader>("PurrAccumulation");
                if (m_Accumulate == null)
                    return false;
                m_KAccumulate = m_Accumulate.FindKernel("Accumulate");
            }
            return true;
        }

        static TextureHandle RandomWriteTarget(RenderGraph renderGraph, TextureHandle like, string name)
        {
            var desc = like.GetDescriptor(renderGraph);
            desc.name = name;
            desc.enableRandomWrite = true;
            desc.msaaSamples = MSAASamples.None;
            desc.clearBuffer = false;
            if (!SystemInfo.IsFormatSupported(desc.format, GraphicsFormatUsage.LoadStore))
                desc.format = GraphicsFormat.R16G16B16A16_SFloat;
            return renderGraph.CreateTexture(desc);
        }

        // the camera's running sums, reallocated when its size changes (fresh: true)
        static History HistoryFor(Camera camera, int width, int height, out bool fresh)
        {
            s_Dead.Clear();
            foreach (var kv in s_Histories)
                if (kv.Key == null)
                    s_Dead.Add(kv.Key);
            foreach (var c in s_Dead)
            {
                s_Histories[c].Release();
                s_Histories.Remove(c);
            }
            fresh = false;
            if (!s_Histories.TryGetValue(camera, out var h))
                s_Histories[camera] = h = new History();
            if (h.a == null || h.width != width || h.height != height)
            {
                h.Release();
                h.a = Alloc(width, height, "PURR Accumulation A " + camera.name);
                h.b = Alloc(width, height, "PURR Accumulation B " + camera.name);
                h.width = width;
                h.height = height;
                fresh = true;
            }
            return h;
        }

        static RTHandle Alloc(int w, int h, string name) =>
            RTHandles.Alloc(w, h, colorFormat: GraphicsFormat.R32G32B32A32_SFloat, enableRandomWrite: true, filterMode: FilterMode.Point,
                wrapMode: TextureWrapMode.Clamp, name: name);

        // what the view and the lights look like: a change restarts path tracing's average
        static ulong ViewKey(Camera camera, UniversalLightData lightData)
        {
            ulong h = 14695981039346656037UL;
            var view = camera.worldToCameraMatrix;
            var proj = camera.projectionMatrix;
            for (int i = 0; i < 16; ++i)
            {
                h = Mix(h, view[i]);
                h = Mix(h, proj[i]);
            }
            var lights = lightData.visibleLights;
            for (int i = 0; i < lights.Length; ++i)
            {
                var light = lights[i];
                var m = light.localToWorldMatrix;
                for (int j = 0; j < 16; ++j)
                    h = Mix(h, m[j]);
                var c = light.finalColor;
                h = Mix(h, c.r);
                h = Mix(h, c.g);
                h = Mix(h, c.b);
                h = Mix(h, light.range);
                h = Mix(h, light.spotAngle);
            }
            return h;
        }

        static ulong Mix(ulong h, float f) => (h ^ (uint)BitConverter.SingleToInt32Bits(f)) * 1099511628211UL;
    }
}
