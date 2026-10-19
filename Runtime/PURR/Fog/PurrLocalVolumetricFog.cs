using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Local Volumetric Fog: HDRP's Local Volumetric Fog on PURR - a box of fog (its own mean free path and albedo) added
    /// to PURR Volumetric Fog's medium where it overlaps the volumetric range, fading in over the blend distance from each
    /// face. The global PURR Fog with Volumetric Fog must be on (as in HDRP); the analytic fog beyond the range does not see
    /// it. The box is the object's transform (position, rotation, scale) times Size; up to 32 boxes nearest the camera. An
    /// optional 3D density mask (tiled, scrolling) shapes the density inside the box.
    /// </summary>
    [ExecuteAlways]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrLocalFog.png")]
    [AddComponentMenu("Rendering/PURR Local Volumetric Fog")]
    public sealed class PurrLocalVolumetricFog : MonoBehaviour
    {
        [Tooltip("The fog's colour: the scattered fraction of the light it absorbs and scatters (HDRP's single scattering albedo).")]
        public Color albedo = Color.white;

        [Tooltip("Distance (m) light travels in the fog before 63 % of it is absorbed or scattered: smaller is denser.")]
        [Min(0.05f)]
        public float meanFreePath = 10f;

        [Tooltip("The box (m) in the object's space, centred on its position.")]
        public Vector3 size = new Vector3(10f, 10f, 10f);

        [Tooltip("Distance (m) from each face over which the density fades in (in the object's space, at most half the box).")]
        [Min(0f)]
        public float blendDistance = 1f;

        [Tooltip("The box fades out between this distance (m) from the camera and Distance Fade End (HDRP's distance fade); End 0: no fade.")]
        [Min(0f)]
        public float distanceFadeStart = 0f;

        [Min(0f)]
        public float distanceFadeEnd = 0f;

        [Tooltip("3D texture that scales the density inside the box (HDRP's Density Mask Texture): its alpha channel, or red where it has no alpha. Resampled to 64^3 (up to 8 different masks per frame).")]
        public Texture3D densityMask;

        [Tooltip("Repetitions of the density mask across the box per axis.")]
        public Vector3 maskTiling = Vector3.one;

        [Tooltip("Scrolling of the density mask (box sizes per second, per axis): drifting mist.")]
        public Vector3 maskScrollSpeed = Vector3.zero;

        static readonly List<PurrLocalVolumetricFog> s_Active = new List<PurrLocalVolumetricFog>();

        /// <summary>The enabled boxes of the loaded scenes.</summary>
        internal static List<PurrLocalVolumetricFog> active => s_Active;

        void OnEnable() => s_Active.Add(this);
        void OnDisable() => s_Active.Remove(this);

        /// <summary>Extinction (1/m) of the fog.</summary>
        public float extinction => 1f / Mathf.Max(meanFreePath, 0.05f);

        /// <summary>The box's world matrix (the unit cube -0.5..0.5 to world).</summary>
        internal Matrix4x4 BoxToWorld() => transform.localToWorldMatrix * Matrix4x4.Scale(Vector3.Max(size, Vector3.one * 1e-3f));

        void OnValidate()
        {
            size = Vector3.Max(size, Vector3.zero);
            distanceFadeEnd = Mathf.Max(distanceFadeEnd, distanceFadeStart);
        }

#if UNITY_EDITOR
        void OnDrawGizmos()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(albedo.r, albedo.g, albedo.b, 0.5f);
            Gizmos.DrawWireCube(Vector3.zero, size);
        }

        void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(albedo.r, albedo.g, albedo.b, 0.25f);
            Vector3 inner = Vector3.Max(size - 2f * blendDistance * Vector3.one, Vector3.zero);
            Gizmos.DrawWireCube(Vector3.zero, inner);
        }
#endif
    }
}
