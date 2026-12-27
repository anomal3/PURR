using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>PURR Water: one surface's decal region textures (HDRP's deformation buffers and foam buffers).</summary>
    sealed class PurrWaterDecalRegion
    {
        public RenderTexture deformationRaw, deformation, deformationSG;
        public readonly RenderTexture[] foam = new RenderTexture[2];
        public int currentFoam;
        public Vector4 previousFoamRegion = new Vector4(float.NaN, 0f, 0f, 0f);
        public float maxInjectedFoam;
        public bool deformationActive, foamActive, foamNeedsClear;
        public readonly MaterialPropertyBlock[] batches = new MaterialPropertyBlock[PurrWaterDecalSystem.k_MaxDecals / PurrWaterDecalSystem.k_Batch];
        public readonly MaterialPropertyBlock filterProperties = new MaterialPropertyBlock();
        public readonly MaterialPropertyBlock gradientProperties = new MaterialPropertyBlock();
        public readonly MaterialPropertyBlock foamProperties = new MaterialPropertyBlock();

        public RenderTexture FoamBuffer => foam[currentFoam];

        static RenderTexture Create(int res, GraphicsFormat format, string name)
        {
            var desc = new RenderTextureDescriptor(res, res, format, GraphicsFormat.None) { msaaSamples = 1, useMipMap = false, autoGenerateMips = false };
            var rt = new RenderTexture(desc) { name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            rt.Create();
            return rt;
        }

        public bool EnsureDeformation(int res)
        {
            if (deformation != null && (deformation.width != res || !deformation.IsCreated()))
                ReleaseDeformation();
            if (deformation == null)
            {
                deformationRaw = Create(res, PurrWaterDecalSystem.s_HeightFormat, "PURR Water Deformation Decals");
                deformation = Create(res, PurrWaterDecalSystem.s_HeightFormat, "PURR Water Deformation");
                deformationSG = Create(res, PurrWaterDecalSystem.s_GradientFormat, "PURR Water Deformation Surface Gradient");
            }
            return true;
        }

        public bool EnsureFoam(int res)
        {
            if (foam[0] != null && (foam[0].width != res || !foam[0].IsCreated() || !foam[1].IsCreated()))
                ReleaseFoam();
            if (foam[0] == null)
            {
                foam[0] = Create(res, PurrWaterDecalSystem.s_FoamFormat, "PURR Water Decal Foam");
                foam[1] = Create(res, PurrWaterDecalSystem.s_FoamFormat, "PURR Water Decal Foam Tmp");
                currentFoam = 0;
                foamNeedsClear = true;
                previousFoamRegion = new Vector4(float.NaN, 0f, 0f, 0f);
            }
            return true;
        }

        public void ReleaseDeformation()
        {
            CoreUtils.Destroy(deformationRaw);
            CoreUtils.Destroy(deformation);
            CoreUtils.Destroy(deformationSG);
            deformationRaw = deformation = deformationSG = null;
            deformationActive = false;
        }

        public void ReleaseFoam()
        {
            CoreUtils.Destroy(foam[0]);
            CoreUtils.Destroy(foam[1]);
            foam[0] = foam[1] = null;
            foamActive = false;
            maxInjectedFoam = 0f;
        }

        public void Release()
        {
            ReleaseDeformation();
            ReleaseFoam();
        }
    }

    /// <summary>
    /// PURR Water Decals (HDRP's HDRenderPipeline.WaterSystem.Decals.cs): once a frame the decal region of every surface
    /// with Deformation or Foam follows its anchor (the main camera), the decals overlapping a region are culled, their
    /// materials rendered into the decal atlas where needed (a shelf-packed RGBA half texture: deformation, surface foam,
    /// deep foam), then each region's deformation is the sum of the decals' heights x amplitude (filtered, with its surface
    /// gradients) and its foam accumulates the decals' foam x dimmers over time and fades (HDRP's foam persistence), moved
    /// with the region. Raster passes only (PurrWaterDecalComposite.shader): Mobile quality gets them too.
    /// </summary>
    static class PurrWaterDecalSystem
    {
        internal const int k_MaxDecals = 256;
        internal const int k_Batch = 64; // decals per draw (the composite shader's constant arrays)
        const int k_AtlasMinSize = 1024, k_AtlasMaxSize = 4096;
        const float k_FoamIntensityThreshold = 0.015f;

        static class Ids
        {
            public static readonly int AffectDeformation = Shader.PropertyToID("_AffectDeformation");
            public static readonly int AffectFoam = Shader.PropertyToID("_AffectFoam");
            public static readonly int Data0 = Shader.PropertyToID("_PurrDecalData0");
            public static readonly int Data1 = Shader.PropertyToID("_PurrDecalData1");
            public static readonly int Data2 = Shader.PropertyToID("_PurrDecalData2");
            public static readonly int Region = Shader.PropertyToID("_PurrDecalRegion");
            public static readonly int PrevRegion = Shader.PropertyToID("_PurrDecalPrevRegion");
            public static readonly int AtlasTexel = Shader.PropertyToID("_PurrDecalAtlasTexel");
            public static readonly int Frame = Shader.PropertyToID("_PurrDecalFrame");
            public static readonly int Atlas = Shader.PropertyToID("_PurrDecalAtlas");
            public static readonly int Source = Shader.PropertyToID("_PurrDecalSource");
        }

        // composite passes (PurrWaterDecalComposite.shader)
        const int k_PassDeformation = 0, k_PassFoam = 1, k_PassAttenuate = 2, k_PassReproject = 3, k_PassFilter = 4, k_PassGradient = 5;

        sealed class Slot
        {
            public int x, y, w, h;
            public bool placed, dirty;
            public int lastUsedFrame;
            public Material material;
            public MaterialPropertyBlock properties;
            public Vector4 scaleOffset;
        }

        readonly struct SlotKey : IEquatable<SlotKey>
        {
            readonly Object m_Owner;
            readonly int m_Width, m_Height;

            public SlotKey(Object owner, int width, int height)
            {
                m_Owner = owner;
                m_Width = width;
                m_Height = height;
            }

            public bool Equals(SlotKey other) => ReferenceEquals(m_Owner, other.m_Owner) && m_Width == other.m_Width && m_Height == other.m_Height;
            public override bool Equals(object obj) => obj is SlotKey other && Equals(other);
            public override int GetHashCode() => ((m_Owner != null ? m_Owner.GetHashCode() : 0) * 397 ^ m_Width) * 397 ^ m_Height;
        }

        sealed class Shelf
        {
            public int y, h, x;
        }

        internal static GraphicsFormat s_HeightFormat, s_GradientFormat, s_FoamFormat, s_AtlasFormat;
        static bool s_FormatsChecked, s_Supported;

        static Material s_CompositeMaterial, s_DefaultMaterial;
        static bool s_LoadFailed;
        static RenderTexture s_Atlas;
        static int s_AtlasSize;
        static readonly Dictionary<SlotKey, Slot> s_Slots = new Dictionary<SlotKey, Slot>();
        static readonly List<Shelf> s_Shelves = new List<Shelf>();
        static readonly List<Slot> s_SlotScratch = new List<Slot>();
        static readonly List<SlotKey> s_KeyScratch = new List<SlotKey>();
        static bool s_AtlasErrorLogged, s_CountWarningLogged;

        static readonly PurrWaterDecal[] s_Visible = new PurrWaterDecal[k_MaxDecals];
        static readonly Slot[] s_VisibleSlots = new Slot[k_MaxDecals];
        static readonly Vector4[] s_Data0 = new Vector4[k_MaxDecals]; // xy: position (world x, z), z: rotation (rad), w: deep foam dimmer
        static readonly Vector4[] s_Data1 = new Vector4[k_MaxDecals]; // xy: size (m), z: amplitude (m), w: surface foam dimmer
        static readonly Vector4[] s_Data2 = new Vector4[k_MaxDecals]; // the atlas slot's scale (xy) and offset (zw); x < 0: none
        static readonly Vector4[] s_BatchScratch = new Vector4[k_Batch];
        static readonly List<PurrWaterSurface> s_Regions = new List<PurrWaterSurface>();
        static int s_Count, s_PreparedFrame = -1;
        static bool s_AnyDeformation, s_AnyFoam;
        static float s_MaxDeformation, s_DeltaTime, s_LastTime = -1f;

        static bool Supported
        {
            get
            {
                if (!s_FormatsChecked)
                {
                    s_FormatsChecked = true;
                    s_HeightFormat = Pick(GraphicsFormatUsage.Blend, GraphicsFormat.R16_SFloat, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R32_SFloat);
                    s_FoamFormat = Pick(GraphicsFormatUsage.Blend, GraphicsFormat.R16G16_SFloat, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R32G32_SFloat);
                    s_GradientFormat = Pick(GraphicsFormatUsage.Render, GraphicsFormat.R16G16_SFloat, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R32G32_SFloat);
                    s_AtlasFormat = Pick(GraphicsFormatUsage.Render, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.R32G32B32A32_SFloat);
                    s_Supported = s_HeightFormat != GraphicsFormat.None && s_FoamFormat != GraphicsFormat.None &&
                                  s_GradientFormat != GraphicsFormat.None && s_AtlasFormat != GraphicsFormat.None;
                }
                return s_Supported;
            }
        }

        static GraphicsFormat Pick(GraphicsFormatUsage usage, params GraphicsFormat[] formats)
        {
            foreach (var f in formats)
                if (SystemInfo.IsFormatSupported(f, usage) && SystemInfo.IsFormatSupported(f, GraphicsFormatUsage.Render))
                    return f;
            return GraphicsFormat.None;
        }

        static bool LoadMaterials()
        {
            if (s_CompositeMaterial != null)
                return true;
            if (s_LoadFailed)
                return false;
            var composite = Resources.Load<Shader>("PurrWater/PurrWaterDecalComposite");
            var decal = Resources.Load<Shader>("PurrWater/PurrWaterDecal");
            if (composite == null || !composite.isSupported)
            {
                s_LoadFailed = true;
                return false;
            }
            s_CompositeMaterial = CoreUtils.CreateEngineMaterial(composite);
            if (decal != null && decal.isSupported)
            {
                s_DefaultMaterial = CoreUtils.CreateEngineMaterial(decal);
                s_DefaultMaterial.SetFloat("_Mode", 1f); // the circle
            }
            return true;
        }

        internal static void Cleanup()
        {
            CoreUtils.Destroy(s_CompositeMaterial);
            CoreUtils.Destroy(s_DefaultMaterial);
            s_CompositeMaterial = s_DefaultMaterial = null;
            s_LoadFailed = false;
            CoreUtils.Destroy(s_Atlas);
            s_Atlas = null;
            s_AtlasSize = 0;
            s_Slots.Clear();
            s_Shelves.Clear();
            s_PreparedFrame = -1;
            s_Count = 0;
            Array.Clear(s_Visible, 0, s_Visible.Length);
            Array.Clear(s_VisibleSlots, 0, s_VisibleSlots.Length);
            foreach (var s in PurrWaterSurface.surfaces)
            {
                s.decalRegion?.Release();
                s.decalRegion = null;
            }
        }

        /// <summary>The largest deformation (m) the decals may add to a surface this frame (its bounds).</summary>
        internal static float MaxDeformation(PurrWaterSurface s)
        {
            PrepareFrame();
            return s.decalRegion != null && s.decalRegion.deformationActive ? s_MaxDeformation : 0f;
        }

        static bool Affects(Material material, int id) => material.HasProperty(id) && material.GetFloat(id) != 0f;

        #region Atlas

        static bool EnsureAtlas(int size)
        {
            if (s_Atlas != null && s_AtlasSize == size && s_Atlas.IsCreated())
                return true;
            CoreUtils.Destroy(s_Atlas);
            var desc = new RenderTextureDescriptor(size, size, s_AtlasFormat, GraphicsFormat.None) { msaaSamples = 1, useMipMap = false, autoGenerateMips = false };
            s_Atlas = new RenderTexture(desc) { name = "PURR Water Decal Atlas", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
            s_Atlas.Create();
            s_AtlasSize = size;
            foreach (var slot in s_Slots.Values)
                slot.dirty = true;
            return true;
        }

        static bool Place(Slot slot)
        {
            int size = s_AtlasSize;
            if (slot.w > size || slot.h > size)
                return false;
            Shelf best = null;
            foreach (var shelf in s_Shelves)
            {
                if (slot.h <= shelf.h && shelf.x + slot.w <= size && (best == null || shelf.h < best.h))
                    best = shelf;
            }
            if (best == null)
            {
                int top = s_Shelves.Count > 0 ? s_Shelves[s_Shelves.Count - 1].y + s_Shelves[s_Shelves.Count - 1].h : 0;
                if (top + slot.h > size)
                    return false;
                best = new Shelf { y = top, h = slot.h, x = 0 };
                s_Shelves.Add(best);
            }
            slot.x = best.x;
            slot.y = best.y;
            best.x += slot.w;
            slot.placed = true;
            slot.dirty = true;
            float inv = 1f / size;
            slot.scaleOffset = new Vector4(slot.w * inv, slot.h * inv, slot.x * inv, slot.y * inv);
            return true;
        }

        // drops the slots unused this frame and packs the others again, the tallest first
        static bool Relayout(int frame)
        {
            s_KeyScratch.Clear();
            foreach (var pair in s_Slots)
                if (pair.Value.lastUsedFrame != frame)
                    s_KeyScratch.Add(pair.Key);
            foreach (var key in s_KeyScratch)
                s_Slots.Remove(key);
            s_SlotScratch.Clear();
            s_SlotScratch.AddRange(s_Slots.Values);
            s_SlotScratch.Sort((a, b) => b.h != a.h ? b.h.CompareTo(a.h) : b.w.CompareTo(a.w));
            s_Shelves.Clear();
            bool success = true;
            foreach (var slot in s_SlotScratch)
            {
                slot.placed = false;
                success &= Place(slot);
            }
            return success;
        }

        static Slot Reserve(PurrWaterDecal decal, Material material, int frame, ref bool needRelayout)
        {
            int w = Mathf.Clamp(decal.resolution.x, 8, 2048), h = Mathf.Clamp(decal.resolution.y, 8, 2048);
            Object owner = decal.HasPropertyBlock() ? (Object)decal : material;
            var key = new SlotKey(owner, w, h);
            if (!s_Slots.TryGetValue(key, out var slot))
            {
                slot = new Slot { w = w, h = h, dirty = true };
                s_Slots.Add(key, slot);
                if (!Place(slot))
                    needRelayout = true;
            }
            slot.lastUsedFrame = frame;
            if (slot.material != material || slot.properties != decal.mpb)
            {
                slot.material = material;
                slot.properties = decal.mpb;
                slot.dirty = true;
            }
            if (decal.updateMode == CustomRenderTextureUpdateMode.Realtime || decal.updateCount != decal.renderedUpdateCount || !Application.isPlaying)
                slot.dirty = true;
            return slot;
        }

        #endregion

        #region Frame

        static Transform Anchor()
        {
            var main = Camera.main;
            Transform anchor = main != null ? main.transform : null;
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                var view = UnityEditor.SceneView.lastActiveSceneView;
                if (view != null && view.camera != null)
                    anchor = view.camera.transform;
            }
#endif
            return anchor;
        }

        static void UpdateRegion(PurrWaterSurface s, Transform anchor)
        {
            if (s.decalRegionAnchor != null)
                anchor = s.decalRegionAnchor;
            Vector2 size = new Vector2(Mathf.Max(s.decalRegionSize.x, 1f), Mathf.Max(s.decalRegionSize.y, 1f));
            Vector2 center = anchor != null ? new Vector2(anchor.position.x, anchor.position.z) : Vector2.zero;
            // in steps of a texel: no crawling of the region's content under a moving camera (HDRP)
            int res = (int)(s.foam ? s.foamResolution : s.deformationRes);
            float step = Mathf.Max(size.x, size.y) / Mathf.Max(res, 1);
            center = new Vector2(Mathf.Round(center.x / step) * step, Mathf.Round(center.y / step) * step);
            s.frameRegionCenter = center;
            s.frameRegionSize = size;
        }

        static void UpdateDeltaTime()
        {
            float now = Application.isPlaying ? Time.time : (float)Time.realtimeSinceStartupAsDouble;
            if (s_LastTime < 0f)
                s_LastTime = now;
            float delta = Mathf.Clamp(now - s_LastTime, 0f, 0.1f);
            s_LastTime = now;
#if UNITY_EDITOR
            if (UnityEditor.EditorApplication.isPaused)
                delta = 0f;
#endif
            s_DeltaTime = delta;
        }

        /// <summary>Once a frame: the regions, the visible decals and their atlas slots (before the surfaces' properties are set).</summary>
        internal static void PrepareFrame()
        {
            int frame = Time.frameCount;
            if (s_PreparedFrame == frame)
                return;
            s_PreparedFrame = frame;
            UpdateDeltaTime();
            s_Count = 0;
            s_AnyDeformation = s_AnyFoam = false;
            s_MaxDeformation = 0f;
            s_Regions.Clear();

            bool enabled = PurrRenderFeatures.Current.waterDecals && Supported && LoadMaterials();
            Transform anchor = Anchor();
            foreach (var s in PurrWaterSurface.surfaces)
            {
                if (s == null || !s.isActiveAndEnabled)
                    continue;
                if (!enabled || (!s.deformation && !s.foam))
                {
                    if (s.decalRegion != null)
                    {
                        s.decalRegion.Release();
                        s.decalRegion = null;
                    }
                    continue;
                }
                UpdateRegion(s, anchor);
                s.decalRegion ??= new PurrWaterDecalRegion();
                s_Regions.Add(s);
            }
            if (s_Regions.Count == 0)
                return;

            // cull the decals against the regions (a bounding circle: the decals turn)
            bool needRelayout = false;
            if (s_Atlas == null || !s_Atlas.IsCreated())
                EnsureAtlas(Mathf.Max(s_AtlasSize, k_AtlasMinSize));
            var decals = PurrWaterDecal.instances;
            for (int d = 0; d < decals.Count; d++)
            {
                var decal = decals[d];
                if (decal == null || !decal.isActiveAndEnabled)
                    continue;
                var material = decal.material != null ? decal.material : s_DefaultMaterial;
                if (material == null)
                    continue;
                bool affectDeformation = Affects(material, Ids.AffectDeformation);
                bool affectFoam = Affects(material, Ids.AffectFoam);
                if (!affectDeformation && !affectFoam)
                    continue;
                Vector3 scale = decal.effectiveScale;
                Vector3 position = decal.transform.position;
                Vector2 size = new Vector2(decal.regionSize.x * Mathf.Abs(scale.x), decal.regionSize.y * Mathf.Abs(scale.z));
                float radiusSquare = 0.25f * (size.x * size.x + size.y * size.y);
                bool deforms = false, foams = false;
                foreach (var s in s_Regions)
                {
                    float dx = Mathf.Abs(position.x - s.frameRegionCenter.x) - s.frameRegionSize.x * 0.5f;
                    float dz = Mathf.Abs(position.z - s.frameRegionCenter.y) - s.frameRegionSize.y * 0.5f;
                    if (dx > 0f && dx * dx > radiusSquare)
                        continue;
                    if (dz > 0f && dz * dz > radiusSquare)
                        continue;
                    deforms |= s.deformation && affectDeformation;
                    foams |= s.foam && affectFoam;
                }
                if (!deforms && !foams)
                    continue;
                if (s_Count >= k_MaxDecals)
                {
                    if (!s_CountWarningLogged)
                        Debug.LogWarning($"PURR Water Decals: more than {k_MaxDecals} decals overlap the water's decal regions; the others are ignored.");
                    s_CountWarningLogged = true;
                    break;
                }
                int i = s_Count++;
                s_Visible[i] = decal;
                s_VisibleSlots[i] = Reserve(decal, material, frame, ref needRelayout);
                float amplitude = deforms ? decal.amplitude * scale.y : 0f;
                float surfaceFoam = foams ? Mathf.Clamp01(decal.surfaceFoamDimmer) : 0f;
                float deepFoam = foams ? Mathf.Clamp01(decal.deepFoamDimmer) : 0f;
                s_Data0[i] = new Vector4(position.x, position.z, -decal.transform.eulerAngles.y * Mathf.Deg2Rad, deepFoam);
                s_Data1[i] = new Vector4(size.x, size.y, amplitude, surfaceFoam);
                if (amplitude != 0f)
                {
                    s_AnyDeformation = true;
                    s_MaxDeformation = Mathf.Max(s_MaxDeformation, Mathf.Abs(amplitude));
                }
                if (surfaceFoam > 0f || deepFoam > 0f)
                    s_AnyFoam = true;
            }

            if (needRelayout && !Relayout(frame))
            {
                // grow the atlas until everything fits
                bool success = false;
                for (int size = s_AtlasSize * 2; size <= k_AtlasMaxSize && !success; size *= 2)
                {
                    EnsureAtlas(size);
                    success = Relayout(frame);
                }
                if (!success && !s_AtlasErrorLogged)
                {
                    Debug.LogError("PURR Water Decals: no more space in the water decal atlas; lower the decals' resolution (shared materials share their place).");
                    s_AtlasErrorLogged = true;
                }
            }
            for (int i = 0; i < s_Count; i++)
            {
                var slot = s_VisibleSlots[i];
                s_Data2[i] = slot.placed ? slot.scaleOffset : new Vector4(-1f, 0f, 0f, 0f);
            }

            // the regions' textures
            foreach (var s in s_Regions)
            {
                var region = s.decalRegion;
                if (s.deformation && s_AnyDeformation)
                    region.deformationActive = region.EnsureDeformation((int)s.deformationRes);
                else if (!s.deformation)
                    region.ReleaseDeformation();
                else
                    region.deformationActive = false;

                if (s.foam && (s_AnyFoam || region.foam[0] != null))
                {
                    // allocated with the first foam decal
                    region.EnsureFoam((int)s.foamResolution);
                    // HDRP: the foam still visible after the last foam decal (in sync with the attenuation pass)
                    if (s_AnyFoam)
                        region.maxInjectedFoam = 1f;
                    else
                        region.maxInjectedFoam *= Mathf.Exp(-s_DeltaTime * s.foamPersistenceMultiplier * 0.5f);
                    region.foamActive = region.maxInjectedFoam > k_FoamIntensityThreshold;
                }
                else if (!s.foam)
                    region.ReleaseFoam();
            }
        }

        #endregion

        #region Rendering

        /// <summary>There are decals or their foam, seen or not (a wake grows and fades behind the camera's back too).</summary>
        internal static bool active => PurrWaterDecal.instances.Count > 0 || s_Regions.Count > 0;

        /// <summary>Renders the atlas slots that need it and every region's deformation and foam (once a frame, PurrWaterSystem.Simulate).</summary>
        internal static void Render(CommandBuffer cmd)
        {
            PrepareFrame();
            if (s_Regions.Count == 0 || s_CompositeMaterial == null)
                return;

            using (new ProfilingScope(cmd, Profiling.Decals))
            {
                // the materials into the atlas
                for (int i = 0; i < s_Count; i++)
                {
                    var slot = s_VisibleSlots[i];
                    var decal = s_Visible[i];
                    if (slot.placed && slot.dirty && slot.material != null)
                    {
                        int pass = slot.material.FindPass("WaterDecal");
                        cmd.SetRenderTarget(s_Atlas);
                        cmd.SetViewport(new Rect(slot.x, slot.y, slot.w, slot.h));
                        cmd.DrawProcedural(Matrix4x4.identity, slot.material, pass >= 0 ? pass : 0, MeshTopology.Triangles, 3, 1, slot.properties);
                        slot.dirty = false;
                    }
                    if (decal != null)
                        decal.renderedUpdateCount = decal.updateCount;
                }

                var atlasTexel = new Vector4(1f / Mathf.Max(s_AtlasSize, 1), 1f / Mathf.Max(s_AtlasSize, 1), 0f, 0f);
                foreach (var s in s_Regions)
                {
                    var region = s.decalRegion;
                    if (region == null)
                        continue;
                    var regionVector = new Vector4(s.frameRegionCenter.x, s.frameRegionCenter.y, 1f / s.frameRegionSize.x, 1f / s.frameRegionSize.y);
                    float decay = Mathf.Exp(-s_DeltaTime * s.foamPersistenceMultiplier * 0.5f);
                    int batches = FillBatches(region, regionVector, atlasTexel, decay);

                    if (region.deformationActive)
                    {
                        int res = region.deformation.width;
                        var frame = new Vector4(s_DeltaTime, decay, 1f / res, res);
                        cmd.SetRenderTarget(region.deformationRaw);
                        cmd.ClearRenderTarget(false, true, Color.clear);
                        DrawDecals(cmd, region, batches, k_PassDeformation);

                        region.filterProperties.SetTexture(Ids.Source, region.deformationRaw);
                        region.filterProperties.SetVector(Ids.Frame, frame);
                        region.filterProperties.SetVector(Ids.Region, regionVector);
                        cmd.SetRenderTarget(region.deformation);
                        cmd.DrawProcedural(Matrix4x4.identity, s_CompositeMaterial, k_PassFilter, MeshTopology.Triangles, 3, 1, region.filterProperties);

                        region.gradientProperties.SetTexture(Ids.Source, region.deformation);
                        region.gradientProperties.SetVector(Ids.Frame, frame);
                        region.gradientProperties.SetVector(Ids.Region, regionVector);
                        cmd.SetRenderTarget(region.deformationSG);
                        cmd.DrawProcedural(Matrix4x4.identity, s_CompositeMaterial, k_PassGradient, MeshTopology.Triangles, 3, 1, region.gradientProperties);
                    }

                    if (region.foamActive && region.foam[0] != null)
                    {
                        if (region.foamNeedsClear)
                        {
                            cmd.SetRenderTarget(region.foam[0]);
                            cmd.ClearRenderTarget(false, true, Color.clear);
                            cmd.SetRenderTarget(region.foam[1]);
                            cmd.ClearRenderTarget(false, true, Color.clear);
                            region.foamNeedsClear = false;
                        }
                        int res = region.FoamBuffer.width;
                        var frame = new Vector4(s_DeltaTime, decay, 1f / res, res);
                        var props = region.foamProperties;
                        props.SetVector(Ids.Frame, frame);
                        props.SetVector(Ids.Region, regionVector);
                        if (region.previousFoamRegion != regionVector)
                        {
                            // the region moved: the foam follows the world into the other buffer, faded
                            props.SetTexture(Ids.Source, region.FoamBuffer);
                            props.SetVector(Ids.PrevRegion, float.IsNaN(region.previousFoamRegion.x) ? regionVector : region.previousFoamRegion);
                            region.currentFoam = 1 - region.currentFoam;
                            cmd.SetRenderTarget(region.FoamBuffer);
                            cmd.DrawProcedural(Matrix4x4.identity, s_CompositeMaterial, k_PassReproject, MeshTopology.Triangles, 3, 1, props);
                            region.previousFoamRegion = regionVector;
                        }
                        else
                        {
                            cmd.SetRenderTarget(region.FoamBuffer);
                            cmd.DrawProcedural(Matrix4x4.identity, s_CompositeMaterial, k_PassAttenuate, MeshTopology.Triangles, 3, 1, props);
                        }
                        if (s_AnyFoam)
                            DrawDecals(cmd, region, batches, k_PassFoam);
                    }
                }
            }
        }

        static int FillBatches(PurrWaterDecalRegion region, Vector4 regionVector, Vector4 atlasTexel, float decay)
        {
            int batches = (s_Count + k_Batch - 1) / k_Batch;
            for (int b = 0; b < batches; b++)
            {
                var mpb = region.batches[b] ??= new MaterialPropertyBlock();
                int start = b * k_Batch, n = Mathf.Min(k_Batch, s_Count - start);
                Copy(s_Data0, start, n);
                mpb.SetVectorArray(Ids.Data0, s_BatchScratch);
                Copy(s_Data1, start, n);
                mpb.SetVectorArray(Ids.Data1, s_BatchScratch);
                Copy(s_Data2, start, n);
                mpb.SetVectorArray(Ids.Data2, s_BatchScratch);
                mpb.SetVector(Ids.Region, regionVector);
                mpb.SetVector(Ids.AtlasTexel, atlasTexel);
                mpb.SetVector(Ids.Frame, new Vector4(s_DeltaTime, decay, 0f, 0f));
                mpb.SetTexture(Ids.Atlas, s_Atlas);
            }
            return batches;
        }

        static void Copy(Vector4[] source, int start, int count)
        {
            Array.Copy(source, start, s_BatchScratch, 0, count);
            for (int i = count; i < k_Batch; i++)
                s_BatchScratch[i] = Vector4.zero;
        }

        static void DrawDecals(CommandBuffer cmd, PurrWaterDecalRegion region, int batches, int pass)
        {
            for (int b = 0; b < batches; b++)
            {
                int n = Mathf.Min(k_Batch, s_Count - b * k_Batch);
                if (n > 0)
                    cmd.DrawProcedural(Matrix4x4.identity, s_CompositeMaterial, pass, MeshTopology.Triangles, 6, n, region.batches[b]);
            }
        }

        static class Profiling
        {
            public static readonly ProfilingSampler Decals = new ProfilingSampler("PURR Water Decals");
        }

        #endregion
    }
}
