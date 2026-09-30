#if VGEO_HDRP || VGEO_URP
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
#if VGEO_HDRP
using UnityEngine.Rendering.HighDefinition;
#else
using UnityEngine.Rendering.Universal; // PHRR on URP
#endif

namespace VGeo
{
    // PHRR: VGeo's instances in PHRR's ray tracing scene (PhrrRtScene: PHRR GI's probe rays, reflections). Each mesh gets a
    // proxy (the finest uniform cut of its DAG with at most phrrGIProxyTriangles triangles, VgProxy), each material bin its
    // source material (transparent bins stay out: light passes them); one geometry per (mesh, material slot, bin) with the
    // matrices of the enabled shadow-casting instances that are not replaced by a finer LOD (lodSelf invalid: terrain
    // leaves, LOD0 of foliage groups).
    public sealed partial class VgWorld
    {
        sealed class PhrrGIProvider : PhrrRtScene.IGeometryProvider
        {
            readonly VgWorld m_World;
            public PhrrGIProvider(VgWorld world) { m_World = world; }
            public int Version => m_World.m_PhrrGIVersion;
            public void AddGeometry(PhrrRtScene.Builder builder) => m_World.AddPhrrRtGeometry(builder);
        }

        PhrrGIProvider m_PhrrGIProvider;
        readonly Dictionary<VirtualGeometryMesh, Mesh> m_PhrrGIProxies = new Dictionary<VirtualGeometryMesh, Mesh>();

        /// <summary>PHRR GI diagnostics: proxy meshes built, their triangles.</summary>
        public (int meshes, long triangles) PhrrGIProxyStats
        {
            get
            {
                long tris = 0;
                foreach (var m in m_PhrrGIProxies.Values)
                    if (m != null)
                        for (int s = 0; s < m.subMeshCount; ++s)
                            tris += m.GetIndexCount(s) / 3;
                return (m_PhrrGIProxies.Count, tris);
            }
        }

        void PhrrGIRegister()
        {
            m_PhrrGIProvider = new PhrrGIProvider(this);
            PhrrRtScene.Register(m_PhrrGIProvider);
        }

        void PhrrGIUnregister()
        {
            if (m_PhrrGIProvider != null)
            {
                PhrrRtScene.Unregister(m_PhrrGIProvider);
                PhrrRtScene.Invalidate(); // the scene loses VGeo's geometry on its next use
            }
            m_PhrrGIProvider = null;
            // after the acceleration structures built from them (rays of frames in flight may still traverse them)
            foreach (var m in m_PhrrGIProxies.Values)
                if (m != null)
                    PhrrRtScene.DestroyAfterScene(m);
            m_PhrrGIProxies.Clear();
        }

        // instances were added, removed, enabled or changed their materials: the scene is rebuilt on its next use
        void AddPhrrRtGeometry(PhrrRtScene.Builder builder)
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
            int maxTris = Mathf.Max(64, m_Settings.phrrGIProxyTriangles);
            foreach (var kv in groups)
            {
                var asset = m_Meshes[kv.Key.mesh].asset;
                if (asset == null)
                    continue;
                var source = kv.Key.bin < m_BinMaterials.Count ? m_BinMaterials[kv.Key.bin] : null;
                if (PhrrRtScene.Builder.IsTransparent(source))
                    continue;
                if (!m_PhrrGIProxies.TryGetValue(asset, out var proxy))
                {
                    proxy = VgProxy.Extract(asset, maxTris, out _);
                    if (proxy != null)
                        proxy.hideFlags = HideFlags.HideAndDontSave;
                    m_PhrrGIProxies[asset] = proxy;
                }
                if (proxy == null || kv.Key.slot >= proxy.subMeshCount || proxy.GetIndexCount(kv.Key.slot) == 0)
                    continue;
                int geometry = builder.AddGeometry(proxy, kv.Key.slot, builder.AddMaterial(source), PhrrRtScene.Builder.FlagsOf(source));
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
        // the version of VGeo's part of PHRR GI's ray tracing scene (instances added, removed, switched on or off): kept
        // on every pipeline (PHRR on URP gets PHRR GI next)
        int m_PhrrGIVersion;
        void PhrrGIChanged() => m_PhrrGIVersion++;
    }
}
