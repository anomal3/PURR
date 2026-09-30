using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PHRR: the local lights of PHRR's ray hits (PhrrRtLights.hlsl) - the point and spot lights nearest to the camera with
    /// their intensity (candela with PHRR's physical units), colour, range and cone. PHRR GI's probe rays light their hits with them (one shadow ray per
    /// hit: lamp light bounces off walls, floors and ceilings), PHRR Reflections' hits without shadow rays.
    /// </summary>
    public static class PhrrRtLights
    {
        /// <summary>Most lights in the buffer (the nearest to the camera).</summary>
        public const int MaxLights = 64;

        /// <summary>Lights whose range ends farther than this from the camera are left out (m).</summary>
        public static float maxDistance = 60f;

        /// <summary>Lights in the buffer after the last update.</summary>
        public static int Count { get; private set; }

        // PhrrRtLight in PhrrRtLights.hlsl (16 floats)
        struct GpuLight
        {
            public Vector3 position;
            public float range;
            public Vector3 color;
            public float minDistance;
            public Vector3 direction;
            public float cosOuter;
            public float cosInner;
            public Vector3 pad;
        }

        static readonly List<Light> s_Lights = new List<Light>();
        static readonly List<(float key, GpuLight light)> s_Candidates = new List<(float, GpuLight)>();
        static readonly GpuLight[] s_Data = new GpuLight[MaxLights];
        static GraphicsBuffer s_Buffer;
        static int s_Updates, s_LastScan = int.MinValue / 2;
        static readonly int k_Lights = Shader.PropertyToID("_PhrrRtLights");
        static readonly int k_Params = Shader.PropertyToID("_PhrrRtLightParams");

        /// <summary>Releases the lights' buffer (a script reload).</summary>
        internal static void Release()
        {
            s_Buffer?.Release();
            s_Buffer = null;
        }

        /// <summary>Gathers the lights around `center` into the buffer (recorded into `cmd`, before the dispatches that bind it); off: none.</summary>
        internal static void Update(CommandBuffer cmd, Vector3 center, bool on)
        {
            if (s_Buffer == null)
                s_Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxLights, 64) { name = "PHRR RT lights" };
            s_Updates++;
            int count = 0;
            if (on)
            {
                // new and removed lights: a scan now and then (enabled state, intensity and transform are read every update)
                if (s_Updates - s_LastScan >= 60)
                {
                    s_LastScan = s_Updates;
                    s_Lights.Clear();
                    s_Lights.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude));
                }
                s_Candidates.Clear();
                foreach (var light in s_Lights)
                {
                    if (light == null || !light.isActiveAndEnabled || (light.type != LightType.Point && light.type != LightType.Spot))
                        continue;
                    float intensity = light.intensity; // candela (PHRR's physical units, PhrrExposure)
                    if (intensity <= 0f || light.range <= 0f)
                        continue;
                    var tr = light.transform;
                    var p = tr.position;
                    float key = Vector3.Distance(p, center) - light.range;
                    if (key > maxDistance)
                        continue;
                    var c = light.color.linear;
                    if (light.useColorTemperature)
                        c *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
                    float k = intensity / Mathf.PI;
                    bool spot = light.type == LightType.Spot;
                    s_Candidates.Add((key, new GpuLight
                    {
                        position = p,
                        range = light.range,
                        color = new Vector3(c.r * k, c.g * k, c.b * k),
                        minDistance = Mathf.Max(0.1f, light.shapeRadius),
                        direction = tr.forward,
                        cosOuter = spot ? Mathf.Cos(0.5f * light.spotAngle * Mathf.Deg2Rad) : -2f,
                        cosInner = spot ? Mathf.Cos(0.5f * Mathf.Min(light.innerSpotAngle, light.spotAngle - 0.1f) * Mathf.Deg2Rad) : 1f,
                    }));
                }
                s_Candidates.Sort((a, b) => a.key.CompareTo(b.key));
                count = Mathf.Min(MaxLights, s_Candidates.Count);
                for (int i = 0; i < count; ++i)
                    s_Data[i] = s_Candidates[i].light;
            }
            Count = count;
            if (count > 0)
                cmd.SetBufferData(s_Buffer, s_Data, 0, 0, count);
        }

        /// <summary>Binds the lights to a compute kernel (always: an unbound buffer skips the dispatch).</summary>
        internal static void Bind(CommandBuffer cmd, ComputeShader shader, int kernel)
        {
            if (s_Buffer == null)
                s_Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxLights, 64) { name = "PHRR RT lights" };
            cmd.SetComputeBufferParam(shader, kernel, k_Lights, s_Buffer);
            cmd.SetComputeVectorParam(shader, k_Params, new Vector4(Count, 0f, 0f, 0f));
        }
    }
}
