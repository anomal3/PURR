using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: HDRP's Planar Reflection Probe - a mirrored camera renders the scene reflected in the plane through the
    /// transform's position with normal transform.up (oblique near plane on the mirror) before each Game / Scene view camera
    /// that sees the probe's influence box; PURR/Lit, URP Lit and Shader Graph Lit surfaces inside the box take their
    /// reflection from it (rough ones from its blurred mips) instead of the reflection probes and PURR GI's - floors, water,
    /// mirrors. One probe per camera (the nearest whose box is in view); PURR Reflections' traced reflection still wins
    /// where it runs. See <see cref="PurrPlanarReflections"/>.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrPlanar.png")]
    [AddComponentMenu("Rendering/PURR Planar Reflection Probe")]
    public sealed class PurrPlanarReflectionProbe : MonoBehaviour
    {
        internal static readonly List<PurrPlanarReflectionProbe> s_Active = new List<PurrPlanarReflectionProbe>();

        [Tooltip("Size of the influence box (local axes, metres) centred on the mirror's position: surfaces inside take the planar reflection.")]
        public Vector3 influenceSize = new Vector3(10f, 1f, 10f);

        [Tooltip("Distance (m) from the box's faces over which the planar reflection fades into the other reflections.")]
        [Min(0f)]
        public float blendDistance = 0.5f;

        [Tooltip("How strongly the planar reflection replaces the others (0..1).")]
        [Range(0f, 1f)]
        public float weight = 1f;

        [Tooltip("The capture's height as a fraction of the viewing camera's (0.5: half resolution).")]
        [Range(0.125f, 1f)]
        public float resolutionScale = 0.5f;

        [Tooltip("Largest capture height (pixels).")]
        [Range(64, 4096)]
        public int maxResolution = 1024;

        [Tooltip("Layers the mirrored camera renders.")]
        public LayerMask cullingMask = -1;

        [Tooltip("Offset (m) of the mirrored camera's near plane above the mirror: hides geometry that touches it.")]
        [Min(0f)]
        public float clipPlaneOffset = 0.01f;

        [Tooltip("Rough surfaces read the capture's blurred mips (HDRP's Rough Reflections); off: every surface the sharp capture.")]
        public bool roughReflections = true;

        [Tooltip("Far plane of the mirrored camera (m); 0: the viewing camera's.")]
        [Min(0f)]
        public float farClipPlane;

        [Tooltip("The mirrored camera renders shadow maps of its own. Off: no shadows in the mirror - the largest saving on a rippled surface like water, where they can hardly be told.")]
        public bool renderShadows = true;

        [Tooltip("LOD bias of the mirrored camera, times the quality settings' (0.5: simpler models, and small objects disappear earlier).")]
        [Range(0.1f, 2f)]
        public float lodBias = 1f;

        [Tooltip("The mirrored camera renders every n-th frame; the frames between reuse its last image, which stays in place in the world. A camera that turns out of that image renders at once. 1: every frame.")]
        [Range(1, 8)]
        public int frameInterval = 1;

        [Tooltip("How much wider than the viewing camera the mirrored one sees. Above 1 the reflection does not fade out at the screen's edges, and between two captures (Frame Interval) the camera can turn a little.")]
        [Range(1f, 1.5f)]
        public float fieldOfViewScale = 1.12f;

        [Tooltip("How far away (m) the reflected objects are assumed to be at least: the farther, the more normal maps and waves distort the reflection. 0: the influence box's faces.")]
        [Min(0f)]
        public float reflectedDistance;

        internal int renderRequest;

        /// <summary>The mirror renders in the next frame whatever <see cref="frameInterval"/> says (camera cuts, explosions).</summary>
        public void RequestRender() => renderRequest++;

        /// <summary>The mirror's plane: normal (transform.up), d (dot(normal, point) + d = 0).</summary>
        public Vector4 plane
        {
            get
            {
                var n = transform.up;
                return new Vector4(n.x, n.y, n.z, -Vector3.Dot(n, transform.position));
            }
        }

        /// <summary>The influence box in world space (axis-aligned bounds of the oriented box).</summary>
        public Bounds worldBounds
        {
            get
            {
                var r = transform.right * (0.5f * influenceSize.x);
                var u = transform.up * (0.5f * influenceSize.y);
                var f = transform.forward * (0.5f * influenceSize.z);
                var e = new Vector3(Mathf.Abs(r.x) + Mathf.Abs(u.x) + Mathf.Abs(f.x), Mathf.Abs(r.y) + Mathf.Abs(u.y) + Mathf.Abs(f.y), Mathf.Abs(r.z) + Mathf.Abs(u.z) + Mathf.Abs(f.z));
                return new Bounds(transform.position, 2f * e);
            }
        }

        void OnEnable() => s_Active.Add(this);

        void OnDisable() => s_Active.Remove(this);

        void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(Vector3.zero, influenceSize);
            Gizmos.DrawLine(Vector3.zero, Vector3.up * 0.5f);
        }
    }
}
