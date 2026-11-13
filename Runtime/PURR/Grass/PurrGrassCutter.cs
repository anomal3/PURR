using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Grass: removes (or thins) the grass inside a box or a vertical cylinder - under buildings, roads, fields, a
    /// campfire. Works at runtime: move it, scale it, enable or disable it, spawn it with a building. The ground inside the
    /// volume's height range is cut (Size.y), the soft edge fades the grass out and shortens it towards the cut.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Rendering/PURR Grass Cutter")]
    public sealed class PurrGrassCutter : MonoBehaviour
    {
        public enum Shape { Box, Cylinder }

        public Shape shape = Shape.Box;
        [Tooltip("The volume's size (times the object's scale). Cylinder: the diameter is the larger of x and z.")]
        public Vector3 size = new Vector3(4f, 4f, 4f);
        [Tooltip("The width of the soft edge just inside the volume, where the grass fades out (metres, 0: a hard edge).")]
        public float softEdge = 0.5f;
        [Tooltip("1 removes all the grass, less thins it.")]
        [Range(0f, 1f)] public float strength = 1f;
        [Tooltip("Only these PURR Grass components (empty: all).")]
        public PurrGrass[] only;

        static readonly List<PurrGrassCutter> s_Cutters = new List<PurrGrassCutter>();
        /// <summary>The enabled cutters.</summary>
        public static IReadOnlyList<PurrGrassCutter> cutters => s_Cutters;

        void OnEnable() => s_Cutters.Add(this);
        void OnDisable() => s_Cutters.Remove(this);

        /// <summary>Whether this cutter applies to a PURR Grass component.</summary>
        public bool Affects(PurrGrass grass)
        {
            if (only == null || only.Length == 0)
                return true;
            foreach (var g in only)
            {
                if (g == grass)
                    return true;
            }
            return false;
        }

        void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.45f, 0.1f, 0.6f);
            DrawShape();
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(1f, 0.45f, 0.1f, 1f);
            DrawShape();
        }

        void DrawShape()
        {
            Vector3 scale = transform.lossyScale;
            Vector3 s = Vector3.Scale(size, new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            if (shape == Shape.Box)
            {
                Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
                Gizmos.DrawWireCube(Vector3.zero, s);
                Gizmos.matrix = Matrix4x4.identity;
                return;
            }
            float r = Mathf.Max(s.x, s.z) * 0.5f;
            Vector3 c = transform.position;
            const int segments = 32;
            for (int i = 0; i < segments; i++)
            {
                float a0 = i * Mathf.PI * 2f / segments, a1 = (i + 1) * Mathf.PI * 2f / segments;
                Vector3 p0 = new Vector3(Mathf.Cos(a0) * r, 0f, Mathf.Sin(a0) * r);
                Vector3 p1 = new Vector3(Mathf.Cos(a1) * r, 0f, Mathf.Sin(a1) * r);
                Vector3 up = new Vector3(0f, s.y * 0.5f, 0f);
                Gizmos.DrawLine(c + p0 + up, c + p1 + up);
                Gizmos.DrawLine(c + p0 - up, c + p1 - up);
                if ((i & 7) == 0)
                    Gizmos.DrawLine(c + p0 - up, c + p0 + up);
            }
        }
    }
}
