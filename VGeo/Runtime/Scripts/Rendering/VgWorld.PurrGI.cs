#if VGEO_HDRP || VGEO_URP
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if VGEO_HDRP
using UnityEngine.Rendering.HighDefinition;
#else
using UnityEngine.Rendering.Universal; // PURR
#endif

namespace VGeo
{
    // PURR: VGeo's instances in PURR's ray tracing scene (PurrRtScene: PURR GI's probe rays, reflections). Each mesh gets a
    // proxy (the finest uniform cut of its DAG with at most purrGIProxyTriangles triangles, VgProxy), each material bin its
    // source material (transparent bins stay out: light passes them); one geometry per (mesh, material slot, bin) with the
    // matrices of the enabled shadow-casting instances that are not replaced by a finer LOD (lodSelf invalid: terrain
    // leaves, LOD0 of foliage groups).
    public sealed partial class VgWorld
    {
        sealed class PurrGIProvider : PurrRtScene.IGeometryProvider
        {
            readonly VgWorld m_World;
            public PurrGIProvider(VgWorld world) { m_World = world; }
            public int Version => m_World.m_PurrGIVersion;
            public void AddGeometry(PurrRtScene.Builder builder) => m_World.AddPurrRtGeometry(builder);
        }

        PurrGIProvider m_PurrGIProvider;
        readonly Dictionary<VirtualGeometryMesh, Mesh> m_PurrGIProxies = new Dictionary<VirtualGeometryMesh, Mesh>();
        readonly Dictionary<VirtualGeometryMesh, float> m_PurrGIProxyErrors = new Dictionary<VirtualGeometryMesh, float>();

        /// <summary>PURR GI diagnostics: proxy meshes built, their triangles.</summary>
        public (int meshes, long triangles) PurrGIProxyStats
        {
            get
            {
                long tris = 0;
                foreach (var m in m_PurrGIProxies.Values)
                    if (m != null)
                        for (int s = 0; s < m.subMeshCount; ++s)
                            tris += m.GetIndexCount(s) / 3;
                return (m_PurrGIProxies.Count, tris);
            }
        }

        void PurrGIRegister()
        {
            m_PurrGIProvider = new PurrGIProvider(this);
            PurrRtScene.Register(m_PurrGIProvider);
        }

        void PurrGIUnregister()
        {
            if (m_PurrGIProvider != null)
            {
                PurrRtScene.Unregister(m_PurrGIProvider);
                PurrRtScene.Invalidate(); // the scene loses VGeo's geometry on its next use
            }
            m_PurrGIProvider = null;
            // after the acceleration structures built from them (rays of frames in flight may still traverse them)
            foreach (var m in m_PurrGIProxies.Values)
                if (m != null)
                    PurrRtScene.DestroyAfterScene(m);
            m_PurrGIProxies.Clear();
            m_PurrGIProxyErrors.Clear();
        }

        // instances were added, removed, enabled or changed their materials: the scene is rebuilt on its next use
        void AddPurrRtGeometry(PurrRtScene.Builder builder)
        {
            var groups = new Dictionary<(int mesh, int slot, int bin), List<Matrix4x4>>();
            for (int h = 0; h < m_InstanceHighWater; ++h)
            {
                var inst = m_Instances[h];
                if ((inst.flags & VgInstanceGpu.FlagEnabled) == 0 || (inst.flags & VgInstanceGpu.FlagShadows) == 0 || inst.lodSelf != VgFormat.Invalid)
                    continue;
                int mi = (int)inst.meshIndex;
                if (mi < 0 || mi >= m_Meshes.Count || m_Meshes[mi] == null)
                    continue;
                var m = Matrix4x4.identity;
                m.SetRow(0, inst.localToWorld0);
                m.SetRow(1, inst.localToWorld1);
                m.SetRow(2, inst.localToWorld2);
                int slots = (int)m_Meshes[mi].gpu.materialCount;
                for (int s = 0; s < slots; ++s)
                {
                    uint bin = m_InstanceBins[(int)inst.materialBase + s];
                    if (bin == VgFormat.Invalid)
                        continue;
                    var key = (mi, s, (int)bin);
                    if (!groups.TryGetValue(key, out var list))
                        groups[key] = list = new List<Matrix4x4>();
                    list.Add(m);
                }
            }
            int maxTris = Mathf.Max(64, m_Settings.purrGIProxyTriangles);
            foreach (var kv in groups)
            {
                var asset = m_Meshes[kv.Key.mesh].asset;
                if (asset == null)
                    continue;
                var source = kv.Key.bin < m_BinMaterials.Count ? m_BinMaterials[kv.Key.bin] : null;
                if (PurrRtScene.Builder.IsTransparent(source))
                    continue;
                if (!m_PurrGIProxies.TryGetValue(asset, out var proxy))
                {
                    proxy = VgProxy.Extract(asset, maxTris, out float error);
                    if (proxy != null)
                        proxy.hideFlags = HideFlags.HideAndDontSave;
                    m_PurrGIProxies[asset] = proxy;
                    m_PurrGIProxyErrors[asset] = error;
                }
                if (proxy == null || kv.Key.slot >= proxy.subMeshCount || proxy.GetIndexCount(kv.Key.slot) == 0)
                    continue;
                // a coarser cut than the rendered one: shadow rays cull its back faces (the terrain's proxy above the dunes'
                // hollows shadowed them in PURR Ray-Traced Shadows and darkened PURR RTAO everywhere)
                var flags = PurrRtScene.Builder.FlagsOf(source);
                if (m_PurrGIProxyErrors.TryGetValue(asset, out float proxyError) && proxyError > 0f)
                    flags |= PurrRtScene.GeometryFlags.Proxy;
                int geometry = builder.AddGeometry(proxy, kv.Key.slot, builder.AddMaterial(source), flags);
                if (geometry >= 0)
                    builder.AddInstances(geometry, kv.Value.ToArray(), kv.Value.Count);
            }
        }
    }
}
#endif

namespace VGeo
{
    public sealed partial class VgWorld
    {
        // the version of VGeo's part of PURR GI's ray tracing scene (instances added, removed, switched on or off): kept
        // on every pipeline (PURR gets PURR GI next)
        int m_PurrGIVersion;
        void PurrGIChanged() => m_PurrGIVersion++;
    }
}
