using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Grass: presses the grass down around this object (a sphere: characters' feet, wheels, a rolling ball, an
    /// explosion). The grass lies down away from the centre and along the movement, and stands up again over the PURR
    /// Grass recovery time. Only where the sphere reaches below the blades' tips.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Rendering/PURR Grass Interactor")]
    public sealed class PurrGrassInteractor : MonoBehaviour
    {
        [Tooltip("The sphere's radius (metres, times the object's largest scale).")]
        public float radius = 0.5f;
        [Range(0f, 1f)] public float strength = 1f;
        [Tooltip("0: full strength over the whole sphere, 1: the strength falls off from the centre to the edge.")]
        [Range(0.05f, 1f)] public float softness = 0.6f;
        [Tooltip("How much the grass lies along the movement rather than away from the centre.")]
        [Range(0f, 2f)] public float followMovement = 0.6f;
        public Vector3 offset;

        static readonly List<PurrGrassInteractor> s_Interactors = new List<PurrGrassInteractor>();
        /// <summary>The enabled interactors.</summary>
        public static IReadOnlyList<PurrGrassInteractor> interactors => s_Interactors;

        Vector3 m_LastPosition;
        Vector2 m_Direction;

        /// <summary>The sphere's centre in world space.</summary>
        public Vector3 center => transform.TransformPoint(offset);

        /// <summary>The sphere's radius in world space.</summary>
        public float worldRadius
        {
            get
            {
                Vector3 s = transform.lossyScale;
                return radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Max(Mathf.Abs(s.y), Mathf.Abs(s.z)));
            }
        }

        /// <summary>The horizontal movement direction (smoothed, 0 when standing).</summary>
        public Vector2 moveDirection => m_Direction;

        void OnEnable()
        {
            s_Interactors.Add(this);
            m_LastPosition = center;
            m_Direction = Vector2.zero;
        }

        void OnDisable() => s_Interactors.Remove(this);

        internal void UpdateMovement(float deltaTime)
        {
            Vector3 p = center;
            Vector3 d = p - m_LastPosition;
            m_LastPosition = p;
            var move = new Vector2(d.x, d.z);
            float speed = deltaTime > 0f ? move.magnitude / deltaTime : 0f;
            Vector2 target = speed > 0.05f && speed < 100f ? move.normalized * Mathf.Clamp01(speed * 0.5f) : Vector2.zero;
            m_Direction = Vector2.Lerp(m_Direction, target, 1f - Mathf.Exp(-deltaTime * 8f));
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.color = new Color(0.3f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireSphere(center, worldRadius);
        }
    }
}
