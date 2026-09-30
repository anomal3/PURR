using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: cached shadow maps of still point and spot lights - the HDRP fork's PHRR shadow cache on URP's additional light
    /// shadow atlas. URP renders every shadowed light's maps every frame (a point light: six cube faces) into an atlas it lays
    /// out again per camera and frame, sorted by the lights' distance to the camera. With the cache each camera keeps its own
    /// atlas across frames and every light keeps its place in it; a light that stays unchanged for a few frames (Shadow Cache
    /// Still Frames) keeps its maps: they are neither culled nor drawn again until the light moves or changes, or a shadow
    /// caster within its range appears, disappears or moves - VGeo reports its instance changes
    /// (<see cref="NotifyCastersChanged(Vector4)"/>), MeshRenderers in the range of a light are polled, skinned meshes there
    /// count as moving every frame. Play Mode and players; project switch Lamp Shadow Cache (Project Settings > Graphics >
    /// URP > PURR), per light Cache Shadows (PURR) (<see cref="UniversalAdditionalLightData.purrShadowCache"/>).
    /// </summary>
    public static class PurrShadowCache
    {
        /// <summary>Runtime switch in addition to the render feature (tests, A/B).</summary>
        public static bool enabled = true;

        /// <summary>Lights whose shadow maps are cached now.</summary>
        public static int CachedLights { get; private set; }

        /// <summary>Shadow maps (slices) drawn in the last frame, all cameras.</summary>
        public static int SlicesRendered { get; private set; }

        /// <summary>Shadow maps (slices) taken from the cache in the last frame, all cameras.</summary>
        public static int SlicesReused { get; private set; }

        /// <summary>Cached lights whose maps were invalidated by a caster change in the last frame.</summary>
        public static int UpdatesThisFrame { get; private set; }

        /// <summary>Caster-change invalidations of cached lights since the start.</summary>
        public static int TotalUpdates { get; private set; }

        struct Tracked
        {
            public Vector3 position;
            public Quaternion rotation;
            public float range, spotAngle, nearPlane;
            public LightType type;
            public LightShadows shadows;
            public int cullingMask, layers;
            public bool optIn;
            public int still;
            public bool cached;
            public int lastSeen;
        }

        static readonly Dictionary<Light, Tracked> s_Lights = new Dictionary<Light, Tracked>();
        static readonly List<Light> s_Keys = new List<Light>();
        static readonly List<Vector4> s_Changed = new List<Vector4>();
        static readonly List<(Renderer renderer, Bounds bounds)> s_Watched = new List<(Renderer, Bounds)>();
        static HashSet<Renderer> s_WatchedSet = new HashSet<Renderer>(), s_WatchedBefore = new HashSet<Renderer>();
        static readonly Dictionary<Camera, View> s_Views = new Dictionary<Camera, View>();
        static readonly List<Camera> s_DeadViews = new List<Camera>();
        static int s_Frame, s_LastScan = int.MinValue / 2;
        static int s_Rendered, s_Reused;
        static bool s_Active;
        static Material s_ClearMaterial;

        /// <summary>A shadow caster appeared, disappeared or moved inside this world sphere (xyz centre, w radius).</summary>
        public static void NotifyCastersChanged(Vector4 worldSphere)
        {
            if (s_Active && worldSphere.w > 0f && s_Lights.Count > 0)
                s_Changed.Add(worldSphere);
        }

        /// <summary>A shadow caster appeared, disappeared or moved inside these world bounds.</summary>
        public static void NotifyCastersChanged(Bounds worldBounds) =>
            NotifyCastersChanged(new Vector4(worldBounds.center.x, worldBounds.center.y, worldBounds.center.z, worldBounds.extents.magnitude));

        /// <summary>Whether this light's shadow maps are cached now (still long enough, cache on).</summary>
        public static bool IsCached(Light light) => s_Active && light != null && s_Lights.TryGetValue(light, out var t) && t.cached;

        /// <summary>Draws this light's shadow maps again in every camera's atlas (its casters changed in a way the cache cannot see).</summary>
        public static void RequestUpdate(Light light)
        {
            if (light != null)
                Invalidate(light);
        }

        internal static Material ClearMaterial
        {
            get
            {
                if (s_ClearMaterial == null)
                {
                    var shader = Resources.Load<Shader>("PurrShadowSliceClear");
                    if (shader != null && shader.isSupported)
                        s_ClearMaterial = CoreUtils.CreateEngineMaterial(shader);
                }
                return s_ClearMaterial;
            }
        }

        // once per context render, after the begin-context callbacks (VGeo's instance changes) and before any camera culls
        internal static void Update()
        {
            s_Frame++;
            SlicesRendered = s_Rendered;
            SlicesReused = s_Reused;
            s_Rendered = s_Reused = 0;
            UpdatesThisFrame = 0;
            var features = PurrRenderFeatures.Current;
            bool active = enabled && features.shadowCache && Application.isPlaying;
            if (!active)
            {
                if (s_Active || s_Views.Count > 0)
                    Release();
                return;
            }
            s_Active = true;

            // views of cameras gone or not rendered for a while give their atlases back
            s_DeadViews.Clear();
            foreach (var kv in s_Views)
                if (kv.Key == null || s_Frame - kv.Value.lastFrame > 300)
                    s_DeadViews.Add(kv.Key);
            foreach (var camera in s_DeadViews)
            {
                s_Views[camera].Release();
                s_Views.Remove(camera);
            }

            if (s_Frame - s_LastScan >= 60)
                Scan();
            PollWatched();

            int stillFrames = Mathf.Max(1, features.shadowCacheStillFrames);
            int cached = 0;
            s_Keys.Clear();
            s_Keys.AddRange(s_Lights.Keys);
            foreach (var light in s_Keys)
            {
                var t = s_Lights[light];
                if (light == null || !light.isActiveAndEnabled || s_Frame - t.lastSeen > 600)
                {
                    s_Lights.Remove(light);
                    Forget(light);
                    continue;
                }
                var now = Capture(light);
                bool changed = (now.position - t.position).sqrMagnitude > 1e-8f || Quaternion.Angle(now.rotation, t.rotation) > 0.01f ||
                    now.range != t.range || now.spotAngle != t.spotAngle || now.nearPlane != t.nearPlane || now.type != t.type ||
                    now.shadows != t.shadows || now.cullingMask != t.cullingMask || now.layers != t.layers || now.optIn != t.optIn;
                now.lastSeen = t.lastSeen;
                now.still = changed ? 0 : t.still + 1;
                now.cached = now.optIn && now.shadows != LightShadows.None && now.still >= stillFrames;
                if (t.cached && (changed || !now.cached))
                    Invalidate(light); // moving / animated: per-frame shadows until it stays still again
                else if (now.cached && s_Changed.Count > 0 && CastersChangedWithin(now.position, now.range))
                {
                    Invalidate(light);
                    UpdatesThisFrame++;
                    TotalUpdates++;
                }
                if (now.cached)
                    cached++;
                s_Lights[light] = now;
            }
            CachedLights = cached;
            s_Changed.Clear();
        }

        static Tracked Capture(Light light)
        {
            var tr = light.transform;
            return new Tracked
            {
                position = tr.position,
                rotation = tr.rotation,
                range = light.range,
                spotAngle = light.spotAngle,
                nearPlane = light.shadowNearPlane,
                type = light.type,
                shadows = light.shadows,
                cullingMask = light.cullingMask,
                layers = light.renderingLayerMask,
                optIn = !light.TryGetComponent<UniversalAdditionalLightData>(out var data) || data.purrShadowCache,
            };
        }

        // a shadowed light a camera lays out this frame: tracked from now on
        static void Register(Light light)
        {
            if (s_Lights.TryGetValue(light, out var t))
            {
                t.lastSeen = s_Frame;
                s_Lights[light] = t;
                return;
            }
            t = Capture(light);
            t.lastSeen = s_Frame;
            s_Lights[light] = t;
        }

        static bool CastersChangedWithin(Vector3 position, float range)
        {
            foreach (var s in s_Changed)
            {
                float r = range + s.w;
                if ((new Vector3(s.x, s.y, s.z) - position).sqrMagnitude <= r * r)
                    return true;
            }
            return false;
        }

        // the renderers that can cast into a tracked light: MeshRenderers / skinned meshes in its range (VGeo's own renderers
        // are disabled and report through NotifyCastersChanged); one that came into a light's range since the last scan (new,
        // enabled or moved there) is a change
        static void Scan()
        {
            s_LastScan = s_Frame;
            s_Watched.Clear();
            (s_WatchedBefore, s_WatchedSet) = (s_WatchedSet, s_WatchedBefore);
            s_WatchedSet.Clear();
            if (s_Lights.Count == 0)
                return;
            foreach (var r in Object.FindObjectsByType<Renderer>())
            {
                if (!(r is MeshRenderer || r is SkinnedMeshRenderer) || !r.enabled || r.shadowCastingMode == ShadowCastingMode.Off)
                    continue;
                var b = r.bounds;
                foreach (var kv in s_Lights)
                {
                    float reach = kv.Value.range + b.extents.magnitude;
                    if ((b.center - kv.Value.position).sqrMagnitude <= reach * reach)
                    {
                        s_Watched.Add((r, b));
                        s_WatchedSet.Add(r);
                        if (!s_WatchedBefore.Contains(r))
                            NotifyCastersChanged(b); // appeared
                        break;
                    }
                }
            }
        }

        static void PollWatched()
        {
            for (int i = 0; i < s_Watched.Count; ++i)
            {
                var (r, old) = s_Watched[i];
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy)
                {
                    NotifyCastersChanged(old); // gone
                    s_WatchedSet.Remove(r);
                    s_Watched.RemoveAt(i--);
                    continue;
                }
                var b = r.bounds;
                if (r is SkinnedMeshRenderer)
                    NotifyCastersChanged(b); // animated in place: its bounds need not change
                else if (b.center != old.center || b.extents != old.extents)
                {
                    NotifyCastersChanged(old);
                    NotifyCastersChanged(b);
                    s_Watched[i] = (r, b);
                }
            }
        }

        static void Invalidate(Light light)
        {
            foreach (var view in s_Views.Values)
                view.Invalidate(light);
        }

        static void Forget(Light light)
        {
            foreach (var view in s_Views.Values)
                view.placements.Remove(light);
        }

        internal static void Release()
        {
            foreach (var view in s_Views.Values)
                view.Release();
            s_Views.Clear();
            s_Lights.Clear();
            s_Watched.Clear();
            s_WatchedSet.Clear();
            s_Changed.Clear();
            s_Active = false;
            CachedLights = 0;
        }

        internal static void Dispose()
        {
            Release();
            CoreUtils.Destroy(s_ClearMaterial);
            s_ClearMaterial = null;
        }

        /// <summary>
        /// The camera's cached atlas for this frame after URP laid out its additional light shadows: every light laid out
        /// gets its place of the last frames back (new ones a free place, the least recently used give theirs up when the
        /// atlas is full); null when the cache does not serve this camera (URP's per-frame atlas then).
        /// </summary>
        internal static View BeginCamera(UniversalCameraData cameraData, UniversalLightData lightData, UniversalShadowData shadowData)
        {
            if (!s_Active || !shadowData.supportsAdditionalLightShadows || cameraData.isPreviewCamera ||
                (cameraData.cameraType != CameraType.Game && cameraData.cameraType != CameraType.SceneView) ||
                (cameraData.camera.targetTexture != null && cameraData.camera.targetTexture.format == RenderTextureFormat.Depth) ||
                ClearMaterial == null)
                return null;
            var camera = cameraData.camera;
            if (!s_Views.TryGetValue(camera, out var view))
                s_Views[camera] = view = new View();
            view.lastFrame = s_Frame;
            return view.Layout(lightData, ref shadowData.shadowAtlasLayout) ? view : null;
        }

        internal static void CountSlice(bool reused)
        {
            if (reused)
                s_Reused++;
            else
                s_Rendered++;
        }

        internal struct SliceRecord
        {
            public bool reusable;
            public Matrix4x4 view, projection;
            public Vector4 bias;
        }

        internal sealed class Placement
        {
            public int resolution, sliceCount, lastUsed;
            public readonly RectInt[] rects = new RectInt[6];
            internal readonly SliceRecord[] records = new SliceRecord[6];
        }

        /// <summary>A camera's cached additional light shadow atlas and the places of its lights in it.</summary>
        internal sealed class View
        {
            internal RTHandle atlas;
            internal int lastFrame;
            internal readonly Dictionary<Light, Placement> placements = new Dictionary<Light, Placement>();
            int m_Frame;

            static readonly List<RectInt> s_Occupied = new List<RectInt>();
            static readonly List<(Light light, int visibleLightIndex, int resolution, int slices)> s_Laid = new List<(Light, int, int, int)>();
            static readonly List<(Light light, Placement placement)> s_Needs = new List<(Light, Placement)>();
            static readonly List<Light> s_Evict = new List<Light>();

            // false: no light laid out (no atlas needed)
            internal bool Layout(UniversalLightData lightData, ref AdditionalLightsShadowAtlasLayout layout)
            {
                m_Frame++;
                s_Laid.Clear();
                var visibleLights = lightData.visibleLights;
                for (int i = 0; i < visibleLights.Length; ++i)
                {
                    if (i == lightData.mainLightIndex || !layout.HasSpaceForLight(i))
                        continue;
                    var light = visibleLights[i].light;
                    if (light == null)
                        continue;
                    Register(light);
                    int slices = ShadowUtils.GetPunctualLightShadowSlicesCount(visibleLights[i].lightType);
                    s_Laid.Add((light, i, layout.GetSliceShadowResolutionRequest(i, 0).allocatedResolution, slices));
                }
                if (s_Laid.Count == 0)
                    return false;
                int size = layout.GetAtlasSize();
                if (ShadowUtils.ShadowRTReAllocateIfNeeded(ref atlas, size, size, 16, name: "_PurrCachedAdditionalShadowAtlas"))
                    placements.Clear(); // a new texture: nothing cached in it

                // lights that keep their places; the others (new, or a new resolution) need one
                s_Needs.Clear();
                foreach (var (light, _, resolution, slices) in s_Laid)
                {
                    if (placements.TryGetValue(light, out var p) && p.resolution == resolution && p.sliceCount == slices)
                    {
                        p.lastUsed = m_Frame;
                        continue;
                    }
                    p = new Placement { resolution = resolution, sliceCount = slices, lastUsed = m_Frame };
                    placements.Remove(light);
                    s_Needs.Add((light, p));
                }
                if (s_Needs.Count > 0)
                {
                    s_Needs.Sort((a, b) => b.placement.resolution.CompareTo(a.placement.resolution));
                    if (!Place(size))
                    {
                        // full even without the places of the lights not laid out this frame: URP's own layout, drawn anew
                        placements.Clear();
                        foreach (var (light, index, resolution, slices) in s_Laid)
                        {
                            var p = new Placement { resolution = resolution, sliceCount = slices, lastUsed = m_Frame };
                            for (int s = 0; s < slices; ++s)
                            {
                                var request = layout.GetSliceShadowResolutionRequest(index, s);
                                p.rects[s] = new RectInt(request.offsetX, request.offsetY, resolution, resolution);
                            }
                            placements[light] = p;
                        }
                    }
                }

                foreach (var (light, index, _, slices) in s_Laid)
                {
                    var p = placements[light];
                    for (int s = 0; s < slices; ++s)
                        layout.PurrSetSliceOffset(index, s, p.rects[s].x, p.rects[s].y);
                }
                return true;
            }

            // places for s_Needs (largest first) in the free parts of the atlas; places of lights not laid out this frame
            // are given up, least recently used first, when there is no room
            bool Place(int size)
            {
                s_Evict.Clear();
                foreach (var kv in placements)
                    if (kv.Value.lastUsed != m_Frame)
                        s_Evict.Add(kv.Key);
                s_Evict.Sort((a, b) => placements[a].lastUsed.CompareTo(placements[b].lastUsed));
                int evicted = 0;
                while (true)
                {
                    s_Occupied.Clear();
                    foreach (var p in placements.Values)
                        for (int s = 0; s < p.sliceCount; ++s)
                            s_Occupied.Add(p.rects[s]);
                    bool all = true;
                    foreach (var (_, p) in s_Needs)
                        if (!Allocate(p, size))
                        {
                            all = false;
                            break;
                        }
                    if (all)
                    {
                        foreach (var (light, p) in s_Needs)
                            placements[light] = p;
                        return true;
                    }
                    if (evicted >= s_Evict.Count)
                        return false;
                    placements.Remove(s_Evict[evicted++]);
                }
            }

            static bool Allocate(Placement p, int size)
            {
                int r = p.resolution, n = 0, first = s_Occupied.Count;
                for (int y = 0; y + r <= size && n < p.sliceCount; y += r)
                    for (int x = 0; x + r <= size && n < p.sliceCount; x += r)
                    {
                        var rect = new RectInt(x, y, r, r);
                        bool free = true;
                        foreach (var o in s_Occupied)
                            if (o.Overlaps(rect))
                            {
                                free = false;
                                break;
                            }
                        if (!free)
                            continue;
                        p.rects[n++] = rect;
                        s_Occupied.Add(rect);
                    }
                if (n == p.sliceCount)
                    return true;
                s_Occupied.RemoveRange(first, s_Occupied.Count - first);
                return false;
            }

            /// <summary>Which of the light's valid slices can be taken from the atlas as they are (bit per slice).</summary>
            internal uint CachedSlices(Light light, uint validMask, Unity.Collections.NativeArray<ShadowSliceData> slices, Vector4 bias)
            {
                if (!IsCached(light) || !placements.TryGetValue(light, out var p))
                    return 0;
                uint mask = 0;
                for (int s = 0; s < p.sliceCount && s < slices.Length; ++s)
                {
                    if ((validMask & (1u << s)) == 0)
                        continue;
                    ref var record = ref p.records[s];
                    var slice = slices[s];
                    if (record.reusable && record.view == slice.viewMatrix && record.projection == slice.projectionMatrix && record.bias == bias)
                        mask |= 1u << s;
                }
                return mask;
            }

            /// <summary>A slice drawn this frame: reusable later if its light is cached now (casters culled for any camera).</summary>
            internal void MarkRendered(Light light, int slice, in Matrix4x4 view, in Matrix4x4 projection, Vector4 bias)
            {
                if (light == null || !placements.TryGetValue(light, out var p) || slice >= p.sliceCount)
                    return;
                p.records[slice] = new SliceRecord { reusable = IsCached(light), view = view, projection = projection, bias = bias };
            }

            internal void Invalidate(Light light)
            {
                if (placements.TryGetValue(light, out var p))
                    for (int s = 0; s < p.records.Length; ++s)
                        p.records[s].reusable = false;
            }

            internal void Release()
            {
                atlas?.Release();
                atlas = null;
                placements.Clear();
            }
        }
    }
}
