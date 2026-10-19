namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR samples: keeps the object floating on a PURR Water Surface in Play Mode - its height and tilt follow the waves
    /// (<see cref="PurrWaterSurface.GetHeight"/> at its centre and two points beside it). A starting point for buoys and
    /// boats.
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrWater.png")]
    [AddComponentMenu("Rendering/PURR Sample Floater")]
    public sealed class PurrSampleFloater : MonoBehaviour
    {
        [Tooltip("The water to float on (empty: the first PURR Water Surface).")]
        public PurrWaterSurface water;

        [Tooltip("How deep (m) the object's pivot sits below the surface.")]
        public float draft = 0.2f;

        [Tooltip("Distance (m) of the points that tilt the object with the waves (about its size).")]
        [Min(0.05f)]
        public float span = 0.6f;

        [Tooltip("How quickly the object follows the waves (1 / s).")]
        [Min(0.1f)]
        public float response = 6f;

        Vector3 m_Start;

        void OnEnable()
        {
            m_Start = transform.position;
        }

        void Update()
        {
            if (water == null)
            {
                var surfaces = PurrWaterSurface.surfaces;
                if (surfaces.Count == 0)
                    return;
                water = surfaces[0];
            }
            Vector3 p = new Vector3(m_Start.x, transform.position.y, m_Start.z);
            float h = water.GetHeight(p);
            float hx = water.GetHeight(p + Vector3.right * span);
            float hz = water.GetHeight(p + Vector3.forward * span);
            Vector3 normal = Vector3.Normalize(new Vector3(h - hx, span, h - hz));
            float k = 1f - Mathf.Exp(-response * Time.deltaTime);
            var target = new Vector3(p.x, h - draft, p.z);
            transform.SetPositionAndRotation(Vector3.Lerp(transform.position, target, k),
                Quaternion.Slerp(transform.rotation, Quaternion.FromToRotation(Vector3.up, normal), k));
        }
    }
}
