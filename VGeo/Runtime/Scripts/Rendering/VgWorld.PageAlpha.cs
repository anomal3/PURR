using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VGeo
{
    // PHRR P2 (step 2): alpha-tested VG casters (foliage) in cached shadow pages (sun clipmap levels, M13 splits).
    //
    //   bins     VG_BIN_PAGE_ALPHA when the material's alpha test is a texture's alpha against a threshold on uv0
    //            (HDRP/Lit with _ALPHATEST_ON; Shader Graphs whose alpha clip reads a recognised texture), or when it
    //            is an opaque graph the shadow raster cannot draw (vertex animation: drawn in its rest pose, no mask).
    //            Views of cached pages rasterise those bins with the shadow-raster bins (Hidden/VGeo/VsmRaster);
    //            HDRP's cascades keep expanding them with their own materials.
    //   masks    one R8 layer per (texture, threshold) of a Texture2DArray (pageAlphaMaskSize, full mip chain). The
    //            texture's alpha is drawn into a temporary target once (Hidden/VGeo/AlphaMask) and read back; the
    //            mips are box-filtered on the CPU and scaled per mip so that the alpha-tested coverage of the top
    //            level is kept (I. Castano, "Computing Alpha Mipmaps", 2010): foliage does not thin out in the
    //            coarse clipmap levels.
    //   per bin  VG_BinAlpha, two float4: (layer or -1, threshold of the mask's alpha, 0, 0), (uv0 scale, offset).
    //   changes  a bin whose mask changes (material edited) resets the cached pages. Wind does not move the
    //            shadows in the pages (cached like everything else).
    public sealed partial class VgWorld
    {
        const uint BinFlagPageAlpha = 128u; // VG_BIN_PAGE_ALPHA

        struct PageAlphaBin
        {
            public bool valid;    // computed from the material with this CRC
            public int crc;       // 0: masks off or no material
            public bool capable;  // the pages draw the bin (VG_BIN_PAGE_ALPHA)
            public int layer;     // its alpha mask, -1: none (opaque)
            public float threshold;
            public Vector4 st;
        }

        static class PageAlphaIds
        {
            public static readonly int BinAlpha = Shader.PropertyToID("VG_BinAlpha");
            public static readonly int Masks = Shader.PropertyToID("_VgAlphaMasks");
            public static readonly int Source = Shader.PropertyToID("_VgMaskSource");
            public static readonly int Lod = Shader.PropertyToID("_VgMaskLod");
        }

        readonly List<PageAlphaBin> m_PageAlphaBins = new List<PageAlphaBin>();
        readonly Dictionary<(Texture, int), int> m_AlphaMaskLayers = new Dictionary<(Texture, int), int>();
        readonly List<byte[]> m_AlphaMaskData = new List<byte[]>(); // every mip of a layer (CPU copy for re-uploads)
        readonly bool[] m_AnyPageBin = new bool[2]; // per cull mode, this frame: bins the page raster draws
        Texture2DArray m_AlphaMasks;
        int m_AlphaMaskSize;
        bool m_AlphaMasksOn;
        GraphicsBuffer m_BinAlphaBuffer;
        bool m_BinAlphaDirty = true;
        Material m_AlphaMaskMaterial;

        /// <summary>PHRR P2 diagnostics: alpha mask layers built so far (textures of alpha-tested casters in the pages).</summary>
        public int AlphaMaskLayerCount => m_AlphaMaskData.Count;

        /// <summary>PHRR P2 diagnostics / tests: the CPU copy of an alpha mask layer (every mip, top level first).</summary>
        public byte[] DebugAlphaMask(int layer) => layer >= 0 && layer < m_AlphaMaskData.Count ? m_AlphaMaskData[layer] : null;

        /// <summary>PHRR P2 diagnostics: the alpha mask layer of the bin of `material` (-1: the pages draw it without a mask, -2: not at all).</summary>
        public int DebugPageAlphaLayer(Material material)
        {
            for (int b = 0; b < m_BinMaterials.Count && b < m_PageAlphaBins.Count; ++b)
                if (m_BinMaterials[b] == material && m_BinRefCount[b] > 0)
                    return (m_BinFlags[b] & BinFlagPageAlpha) != 0 ? m_PageAlphaBins[b].layer : -2;
            return -1;
        }

        // settings changed (mask size, on / off): every mask is built again
        void CheckPageAlphaSettings()
        {
            int size = Mathf.ClosestPowerOfTwo(Mathf.Clamp(m_Settings.pageAlphaMaskSize, 64, 2048));
            bool on = m_Settings.pageAlphaMasks;
            if (size == m_AlphaMaskSize && on == m_AlphaMasksOn)
                return;
            bool first = m_AlphaMaskSize == 0;
            m_AlphaMaskSize = size;
            m_AlphaMasksOn = on;
            m_AlphaMaskLayers.Clear();
            m_AlphaMaskData.Clear();
            if (m_AlphaMasks != null)
                CoreUtils.Destroy(m_AlphaMasks);
            m_AlphaMasks = null;
            if (first)
                return;
            for (int b = 0; b < m_PageAlphaBins.Count; ++b)
                m_PageAlphaBins[b] = new PageAlphaBin { layer = -1 };
            for (int b = 0; b < m_BinMaterials.Count; ++b)
                if (m_BinRefCount[b] > 0)
                    RefreshBin(b);
            InvalidateCachedPages();
        }

        // RefreshBin: the bin's page-alpha state (recomputed when its material changes)
        uint RefreshPageAlpha(int bin, Material source)
        {
            if (m_AlphaMaskSize == 0)
                CheckPageAlphaSettings();
            while (m_PageAlphaBins.Count <= bin)
                m_PageAlphaBins.Add(new PageAlphaBin { layer = -1 });
            var s = m_PageAlphaBins[bin];
            int crc = m_AlphaMasksOn && source != null ? source.ComputeCRC() : 0;
            if (!s.valid || s.crc != crc)
            {
                bool capable = false;
                int layer = -1;
                float threshold = 0f;
                var st = new Vector4(1f, 1f, 0f, 0f);
                if (crc != 0 && PageAlphaSource(source, out var texture, out threshold, out st))
                {
                    layer = texture != null ? AlphaMaskLayer(texture, threshold) : -1;
                    capable = texture == null || layer >= 0;
                }
                bool changed = capable != s.capable || layer != s.layer || (layer >= 0 && (threshold != s.threshold || st != s.st));
                if (changed)
                {
                    m_BinAlphaDirty = true;
                    if (s.valid)
                        InvalidateCachedPages(); // cached pages hold the bin's old shadow
                }
                m_PageAlphaBins[bin] = new PageAlphaBin { valid = true, crc = crc, capable = capable, layer = layer, threshold = threshold, st = st };
                s = m_PageAlphaBins[bin];
            }
            return s.capable ? BinFlagPageAlpha : 0u;
        }

        void InvalidateCachedPages()
        {
            if (m_VsmPool != null)
                ResetVsmPool();
        }

        // The material's alpha test as "alpha of a texture on uv0 (scale, offset) >= threshold", when it is one
        // (texture null: an opaque material the pages draw without a mask).
        static bool PageAlphaSource(Material m, out Texture texture, out float threshold, out Vector4 st)
        {
            texture = null;
            threshold = 0f;
            st = new Vector4(1f, 1f, 0f, 0f);
            if (m == null || m.shader == null || !m.GetShaderPassEnabled("ShadowCaster"))
                return false;
            foreach (var kw in s_NonPageAlphaKeywords)
                if (m.IsKeywordEnabled(kw))
                    return false;
            if (m.shader.name != "HDRP/Lit")
                return GraphAlphaSource(m, out texture, out threshold);
            // HDRP/Lit (LitData.hlsl): lerp(_AlphaRemapMin, _AlphaRemapMax, _BaseColorMap.a) * _BaseColor.a against
            // _AlphaCutoff (the shadow pass: _AlphaCutoffShadow when _UseShadowThreshold), base UV = uv0 * ST
            if (!m.IsKeywordEnabled("_ALPHATEST_ON") || !m.HasProperty("_BaseColorMap"))
                return false;
            if (m.HasProperty("_UVMappingMask") && m.GetVector("_UVMappingMask") != new Vector4(1f, 0f, 0f, 0f))
                return false;
            texture = m.GetTexture("_BaseColorMap");
            if (texture == null || texture.dimension != TextureDimension.Tex2D)
                return false;
            float cutoff = Float(m, "_AlphaCutoff", 0.5f);
            if (Float(m, "_UseShadowThreshold", 0f) > 0.5f)
                cutoff = Float(m, "_AlphaCutoffShadow", cutoff);
            float colorAlpha = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").a : 1f;
            float remapMin = Float(m, "_AlphaRemapMin", 0f), remapMax = Float(m, "_AlphaRemapMax", 1f);
            if (colorAlpha <= 1e-4f || remapMax - remapMin <= 1e-4f)
                return false; // constant or inverted alpha: left to the cascades
            threshold = Mathf.Clamp((cutoff / colorAlpha - remapMin) / (remapMax - remapMin), 0f, 1.001f);
            var scale = m.GetTextureScale("_BaseColorMap");
            var offset = m.GetTextureOffset("_BaseColorMap");
            st = new Vector4(scale.x, scale.y, offset.x, offset.y);
            return true;
        }

        // Shader Graphs and other shaders with alpha clip on: the texture shown as "Base Map" (or referenced as _MainTex,
        // _BaseColorMap, _BaseMap) against the float shown as "Alpha Clip Threshold" (or _AlphaClipThreshold, _AlphaCutoff,
        // _Cutoff; 0.5, the graph block's default, without one), on uv0 without tiling. The graph's other alpha terms
        // (distance fades, vertex colour) and its vertex animation (wind) are not in the pages. Billboards (their quads
        // turn to the view in the vertex stage) stay with the cascades.
        static bool GraphAlphaSource(Material m, out Texture texture, out float threshold)
        {
            texture = null;
            threshold = 0.5f;
            if (m.IsKeywordEnabled("EFFECT_BILLBOARD") || m.renderQueue >= (int)RenderQueue.GeometryLast)
                return false; // billboards turn to the view; transparent materials
            bool clip = m.IsKeywordEnabled("_ALPHATEST_ON") || Float(m, "_AlphaCutoffEnable", 0f) > 0.5f;
            if (!clip)
                // opaque (the shadow raster could not take it: vertex animation): no mask. A graph whose target clips for good
                // (URP's SpeedTree8_PBRLit) says so by its render queue only: left to the cascades, which draw it with its own
                // shader - taken for opaque, its leaves cast the shadows of their whole cards
                return m.renderQueue < (int)RenderQueue.AlphaTest;
            var shader = m.shader;
            int textureRank = int.MaxValue, thresholdRank = int.MaxValue;
            for (int i = 0; i < shader.GetPropertyCount(); ++i)
            {
                string reference = shader.GetPropertyName(i), display = shader.GetPropertyDescription(i);
                var type = shader.GetPropertyType(i);
                if (type == ShaderPropertyType.Texture && shader.GetPropertyTextureDimension(i) == TextureDimension.Tex2D)
                {
                    int rank = Rank(display, reference, s_GraphTextureNames);
                    if (rank < textureRank && m.GetTexture(reference) != null)
                    {
                        textureRank = rank;
                        texture = m.GetTexture(reference);
                    }
                }
                else if (type == ShaderPropertyType.Float || type == ShaderPropertyType.Range)
                {
                    int rank = Rank(display, reference, s_GraphThresholdNames);
                    if (rank < thresholdRank)
                    {
                        thresholdRank = rank;
                        threshold = Mathf.Clamp(m.GetFloat(reference), 0f, 1.001f);
                    }
                }
            }
            return texture != null;
        }

        static readonly string[] s_GraphTextureNames = { "Base Map", "_MainTex", "_BaseColorMap", "_BaseMap", "Base Color Map", "Albedo", "_AlbedoMap" };
        static readonly string[] s_GraphThresholdNames = { "Alpha Clip Threshold", "_AlphaClipThreshold", "_AlphaCutoff", "_Cutoff", "Alpha Cutoff" };

        // position of the property in a list of names (display or reference name, case-insensitive), int.MaxValue: not in it
        static int Rank(string display, string reference, string[] names)
        {
            for (int k = 0; k < names.Length; ++k)
                if (string.Equals(display, names[k], System.StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(reference, names[k], System.StringComparison.OrdinalIgnoreCase))
                    return k;
            return int.MaxValue;
        }

        static float Float(Material m, string name, float fallback) => m.HasProperty(name) ? m.GetFloat(name) : fallback;

        static readonly string[] s_NonPageAlphaKeywords =
        {
            "_VERTEX_DISPLACEMENT", "_PIXEL_DISPLACEMENT", "_DEPTHOFFSET_ON", "_TESSELLATION_DISPLACEMENT", "_TESSELLATION_PHONG",
            "_MAPPING_PLANAR", "_MAPPING_TRIPLANAR",
        };

        int AlphaMaskLayer(Texture texture, float threshold)
        {
            var key = (texture, Mathf.RoundToInt(threshold * 1024f));
            if (m_AlphaMaskLayers.TryGetValue(key, out int layer))
                return layer;
            layer = -1;
            var top = ReadAlphaTop(texture, m_AlphaMaskSize);
            if (top != null)
            {
                layer = m_AlphaMaskData.Count;
                m_AlphaMaskData.Add(BuildAlphaMips(top, m_AlphaMaskSize, threshold));
                UploadAlphaMask(layer);
            }
            m_AlphaMaskLayers[key] = layer; // failures too: never retried per frame
            return layer;
        }

        // The texture's alpha at size x size (its mip at the ratio of the sizes), read back once.
        byte[] ReadAlphaTop(Texture texture, int size)
        {
            if (!SystemInfo.supportsAsyncGPUReadback)
                return null;
            if (m_AlphaMaskMaterial == null)
            {
                var shader = Shader.Find("Hidden/VGeo/AlphaMask");
                if (shader == null || !shader.isSupported)
                    return null;
                m_AlphaMaskMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, name = "VGeo Alpha Mask" };
            }
            var rt = RenderTexture.GetTemporary(new RenderTextureDescriptor(size, size, GraphicsFormat.R8_UNorm, GraphicsFormat.None) { msaaSamples = 1 });
            try
            {
                m_AlphaMaskMaterial.SetTexture(PageAlphaIds.Source, texture);
                m_AlphaMaskMaterial.SetFloat(PageAlphaIds.Lod, Mathf.Max(0f, Mathf.Log(Mathf.Max(texture.width, texture.height) / (float)size, 2f)));
                var cmd = new CommandBuffer { name = "VGeo alpha mask" };
                cmd.SetRenderTarget(rt);
                cmd.DrawProcedural(Matrix4x4.identity, m_AlphaMaskMaterial, 0, MeshTopology.Triangles, 3);
                Graphics.ExecuteCommandBuffer(cmd);
                cmd.Release();
                var request = AsyncGPUReadback.Request(rt, 0, TextureFormat.R8);
                request.WaitForCompletion();
                if (request.hasError)
                    return null;
                var data = request.GetData<byte>();
                return data.Length == size * size ? data.ToArray() : null;
            }
            finally
            {
                m_AlphaMaskMaterial.SetTexture(PageAlphaIds.Source, null);
                RenderTexture.ReleaseTemporary(rt);
            }
        }

        // Mips of a mask: 2 x 2 box filter of the previous (unscaled) level, then scaled so that as many texels pass
        // the threshold as in the top level.
        public static byte[] BuildAlphaMips(byte[] top, int size, float threshold)
        {
            int total = 0;
            for (int s = size; ; s >>= 1)
            {
                total += s * s;
                if (s == 1)
                    break;
            }
            var result = new byte[total];
            System.Array.Copy(top, result, size * size);
            float th = threshold * 255f;
            var prev = new float[size * size];
            for (int i = 0; i < prev.Length; ++i)
                prev[i] = top[i];
            float coverage = CoverageOf(prev, th, 1f);
            int offset = size * size;
            for (int ps = size; ps > 1; ps >>= 1)
            {
                int s = ps >> 1;
                var cur = new float[s * s];
                for (int y = 0; y < s; ++y)
                for (int x = 0; x < s; ++x)
                {
                    int i = 2 * y * ps + 2 * x;
                    cur[y * s + x] = 0.25f * (prev[i] + prev[i + 1] + prev[i + ps] + prev[i + ps + 1]);
                }
                float scale = CoverageScale(cur, th, coverage);
                for (int i = 0; i < cur.Length; ++i)
                    result[offset + i] = (byte)Mathf.Clamp(Mathf.RoundToInt(cur[i] * scale), 0, 255);
                offset += s * s;
                prev = cur;
            }
            return result;
        }

        static float CoverageOf(float[] alpha, float th, float scale)
        {
            int n = 0;
            foreach (var a in alpha)
                if (a * scale >= th)
                    n++;
            return n / (float)alpha.Length;
        }

        // Castano 2010: the scale of a mip whose alpha-tested coverage matches the top level's (coverage grows with the
        // scale; small mips can only come close: the nearer of the two bracketing scales)
        static float CoverageScale(float[] alpha, float th, float target)
        {
            if (th <= 0f || target <= 0f)
                return 1f;
            float lo = 0f, hi = 8f;
            for (int i = 0; i < 14; ++i)
            {
                float mid = 0.5f * (lo + hi);
                if (CoverageOf(alpha, th, mid) < target)
                    lo = mid;
                else
                    hi = mid;
            }
            return Mathf.Abs(CoverageOf(alpha, th, lo) - target) < Mathf.Abs(CoverageOf(alpha, th, hi) - target) ? lo : hi;
        }

        void UploadAlphaMask(int layer)
        {
            int count = m_AlphaMaskData.Count;
            if (m_AlphaMasks == null || m_AlphaMasks.depth < count || m_AlphaMasks.width != m_AlphaMaskSize)
            {
                if (m_AlphaMasks != null)
                    CoreUtils.Destroy(m_AlphaMasks);
                m_AlphaMasks = new Texture2DArray(m_AlphaMaskSize, m_AlphaMaskSize, Mathf.NextPowerOfTwo(Mathf.Max(4, count)), GraphicsFormat.R8_UNorm, TextureCreationFlags.MipChain)
                {
                    name = "VGeo alpha masks", hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat, anisoLevel = 4,
                };
                for (int l = 0; l < count; ++l)
                    WriteAlphaMaskLayer(l);
            }
            else
                WriteAlphaMaskLayer(layer);
            m_AlphaMasks.Apply(false, false);
        }

        void WriteAlphaMaskLayer(int layer)
        {
            var data = m_AlphaMaskData[layer];
            int offset = 0;
            for (int mip = 0, s = m_AlphaMaskSize; mip < m_AlphaMasks.mipmapCount; ++mip, s = Mathf.Max(1, s >> 1))
            {
                m_AlphaMasks.SetPixelData(data, mip, layer, offset);
                offset += s * s;
            }
        }

        // frame start (after the bin flags): per-bin alpha data for the page raster
        void UploadBinAlpha()
        {
            int n = 2 * Mathf.Max(16, m_BinCapacity);
            if (m_BinAlphaBuffer == null || m_BinAlphaBuffer.count < n)
            {
                m_BinAlphaBuffer?.Dispose();
                m_BinAlphaBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 16);
                m_BinAlphaDirty = true;
            }
            if (!m_BinAlphaDirty)
                return;
            m_BinAlphaDirty = false;
            var data = new Vector4[m_BinAlphaBuffer.count];
            for (int b = 0; b < data.Length / 2; ++b)
            {
                bool on = b < m_PageAlphaBins.Count && m_PageAlphaBins[b].layer >= 0 && b < m_BinFlags.Count && (m_BinFlags[b] & BinFlagPageAlpha) != 0;
                // bins without a mask (opaque, shadow raster) test nothing: layer -1
                data[2 * b] = on ? new Vector4(m_PageAlphaBins[b].layer, m_PageAlphaBins[b].threshold, 0f, 0f) : new Vector4(-1f, 0f, 0f, 0f);
                data[2 * b + 1] = on ? m_PageAlphaBins[b].st : new Vector4(1f, 1f, 0f, 0f);
            }
            m_BinAlphaBuffer.SetData(data);
        }

        // before the page raster draws (Hidden/VGeo/VsmRaster reads both)
        void BindPageAlpha(CommandBuffer cmd)
        {
            if (m_BinAlphaBuffer == null)
                UploadBinAlpha();
            if (m_AlphaMasks == null)
            {
                // no mask yet: a one-layer placeholder (never sampled: every bin's layer is -1)
                m_AlphaMasks = new Texture2DArray(4, 4, 1, GraphicsFormat.R8_UNorm, TextureCreationFlags.None)
                    { name = "VGeo alpha masks (empty)", hideFlags = HideFlags.HideAndDontSave };
                m_AlphaMasks.SetPixelData(new byte[16], 0, 0);
                m_AlphaMasks.Apply(false, false);
            }
            cmd.SetGlobalBuffer(PageAlphaIds.BinAlpha, m_BinAlphaBuffer);
            cmd.SetGlobalTexture(PageAlphaIds.Masks, m_AlphaMasks);
        }

        // bins of views of cached pages: shadow-raster bins and alpha-tested bins with a mask; HDRP's own shadow
        // splits: shadow-raster bins only (their alpha-tested bins are expanded and drawn with their materials)
        static uint RasterBinsOf(in SubView v)
        {
            if (v.visRegion > 0)
                return BinFlagResolve;
            if (!v.shadowRaster)
                return 0u;
            return (v.flags & (k_ViewFlagOnlyRaster | k_ViewFlagSkipRaster)) != 0 ? BinFlagShadow | BinFlagPageAlpha : BinFlagShadow;
        }

        void DisposePageAlpha()
        {
            m_BinAlphaBuffer?.Dispose();
            m_BinAlphaBuffer = null;
            if (m_AlphaMasks != null)
                CoreUtils.Destroy(m_AlphaMasks);
            m_AlphaMasks = null;
            if (m_AlphaMaskMaterial != null)
                CoreUtils.Destroy(m_AlphaMaskMaterial);
            m_AlphaMaskMaterial = null;
            m_AlphaMaskLayers.Clear();
            m_AlphaMaskData.Clear();
            m_PageAlphaBins.Clear();
        }
    }
}
