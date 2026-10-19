namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR samples: turns the object (a camera rig) slowly around a point in Play Mode - the samples' cameras orbit their
    /// subject without input code (works with either input system). Hold the space bar to pause (old Input Manager only).
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrCat.png")]
    [AddComponentMenu("Rendering/PURR Sample Turntable")]
    public sealed class PurrSampleTurntable : MonoBehaviour
    {
        [Tooltip("The point the object turns around.")]
        public Vector3 pivot = Vector3.zero;

        [Tooltip("Degrees per second (negative: the other way).")]
        public float degreesPerSecond = 10f;

        [Tooltip("Swing back and forth over this many degrees instead of turning all the way round (0: full turns).")]
        [Min(0f)]
        public float swing = 0f;

        Vector3 m_StartPosition;
        Quaternion m_StartRotation;

        void OnEnable()
        {
            m_StartPosition = transform.position;
            m_StartRotation = transform.rotation;
        }

        void Update()
        {
            float angle = swing > 0f ? Mathf.Sin(Time.time * degreesPerSecond / Mathf.Max(swing, 1e-3f)) * swing * 0.5f : Time.time * degreesPerSecond;
            var turn = Quaternion.AngleAxis(angle, Vector3.up);
            transform.SetPositionAndRotation(pivot + turn * (m_StartPosition - pivot), turn * m_StartRotation);
        }
    }
}
