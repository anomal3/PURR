using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR ray tracing scene: the enabled MeshRenderers of the loaded scenes (opaque and alpha-tested materials, shadow
    /// casters, the first LOD of LODGroups). Polled twice a second: a change of the set, a transform or a material rebuilds
    /// the scene. Renderers replaced by virtual geometry are disabled, so VGeo's proxies never double them.
    /// </summary>
    sealed class PurrRtMeshRenderers : PurrRtScene.IGeometryProvider
    {
        public static readonly PurrRtMeshRenderers Instance = new PurrRtMeshRenderers();

        const double k_PollSeconds = 0.5;
        int m_Version;
        double m_LastPoll = double.MinValue;
        int m_Hash;
        readonly List<MeshRenderer> m_Renderers = new List<MeshRenderer>();
        readonly HashSet<Renderer> m_CoarseLods = new HashSet<Renderer>();
        readonly List<Material> m_Materials = new List<Material>();

        /// <summary>Off: MeshRenderers stay out of the scene.</summary>
        public static bool enabled = true;

        public int Version
        {
            get
            {
                double now = Time.realtimeSinceStartupAsDouble; // wall clock: the editor's frame count stands still in Edit Mode
                if (now - m_LastPoll >= k_PollSeconds || now < m_LastPoll)
                {
                    m_LastPoll = now;
                    int hash = Collect();
                    if (hash != m_Hash)
                    {
                        m_Hash = hash;
                        m_Version++;
                    }
                }
                return m_Version;
            }
        }

        // the renderers the scene takes, and a hash of what matters for it
        int Collect()
        {
            m_Renderers.Clear();
            if (!enabled)
                return 0;
            m_CoarseLods.Clear();
            foreach (var group in Object.FindObjectsByType<LODGroup>(FindObjectsInactive.Exclude))
            {
                if (!group.enabled)
                    continue;
                var lods = group.GetLODs();
                for (int l = 1; l < lods.Length; ++l)
                    foreach (var r in lods[l].renderers)
                        if (r != null)
                            m_CoarseLods.Add(r);
            }
            int hash = 17; // a sum of per-renderer hashes: FindObjectsByType's order is not stable
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude))
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy || r.shadowCastingMode == ShadowCastingMode.Off || m_CoarseLods.Contains(r))
                    continue;
                var filter = r.GetComponent<MeshFilter>();
                var mesh = filter != null ? filter.sharedMesh : null;
                if (mesh == null)
                    continue;
                m_Renderers.Add(r);
                var m = r.localToWorldMatrix;
                unchecked
                {
                    int h = r.GetInstanceID();
                    h = h * 31 + mesh.GetInstanceID();
                    h = h * 31 + m.GetHashCode();
                    r.GetSharedMaterials(m_Materials);
                    foreach (var mat in m_Materials)
                        h = h * 31 + (mat != null ? mat.GetInstanceID() : 0);
                    hash += (h * -1640531535) ^ (h >> 15);
                }
            }
            return hash;
        }

        public void AddGeometry(PurrRtScene.Builder builder)
        {
            if (!enabled)
                return;
            Collect();
            var groups = new Dictionary<int, List<Matrix4x4>>();
            foreach (var r in m_Renderers)
            {
                if (r == null)
                    continue;
                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                r.GetSharedMaterials(m_Materials);
                int subMeshes = Mathf.Min(mesh.subMeshCount, m_Materials.Count);
                var matrix = r.localToWorldMatrix;
                for (int s = 0; s < subMeshes; ++s)
                {
                    var mat = m_Materials[s];
                    if (mat == null || PurrRtScene.Builder.IsTransparent(mat))
                        continue;
                    int geometry = builder.AddGeometry(mesh, s, builder.AddMaterial(mat), PurrRtScene.Builder.FlagsOf(mat));
                    if (geometry < 0)
                        continue;
                    if (!groups.TryGetValue(geometry, out var list))
                        groups[geometry] = list = new List<Matrix4x4>();
                    list.Add(matrix);
                }
            }
            foreach (var kv in groups)
                builder.AddInstances(kv.Key, kv.Value.ToArray(), kv.Value.Count);
        }
    }
}
