using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Water Decal: HDRP's WaterDecal on URP (GameObject > Rendering > PURR Water Decal). A rectangle of Region Size
    /// around the transform (turned by its yaw) whose material is rendered once into PURR's water decal atlas (Resolution,
    /// Update Mode) and then, every frame, into the deformation and foam regions of the PURR Water Surfaces it overlaps
    /// (their Deformation / Foam, Decal Region Size around the main camera or the Decal Region Anchor): the surface rises by
    /// the material's deformation x Amplitude and gets its surface / deep foam x the dimmers. Moving, resizing or fading a
    /// decal (amplitude, dimmers) costs no new render of its material.
    /// The material: shader PURR/Water Decal (a map: R height, G surface foam, B deep foam, or a procedural circle) or any
    /// shader with a pass "WaterDecal" writing (deformation, surface foam, deep foam) and the properties _AffectDeformation /
    /// _AffectFoam (HDRP's names). Without a material: PURR/Water Decal's circle.
    /// </summary>
    [ExecuteAlways]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrWater.png")]
    [AddComponentMenu("Rendering/PURR Water Decal")]
    public class PurrWaterDecal : MonoBehaviour
    {
        #region General

        /// <summary>The scaling mode: Inherit From Hierarchy scales the region and the amplitude by the transform's lossy scale.</summary>
        [Tooltip("Inherit From Hierarchy: the region (x, z) and the amplitude (y) are scaled by the transform's scale. Scale Invariant: the values as they are.")]
        public DecalScaleMode scaleMode = DecalScaleMode.InheritFromHierarchy;

        /// <summary>The size (m) of the decal along the transform's X and Z.</summary>
        [Tooltip("Size (m) of the decal along the transform's X (u) and Z (v).")]
        public Vector2 regionSize = new Vector2(20.0f, 20.0f);

        /// <summary>The height (m) of the deformation where the material writes 1.</summary>
        [Tooltip("Height (m) of the deformation where the material writes 1 (negative: troughs).")]
        public float amplitude = 2.0f;

        /// <summary>The dimmer of the surface foam.</summary>
        [Range(0.0f, 1.0f)]
        public float surfaceFoamDimmer = 1.0f;

        /// <summary>The dimmer of the deep foam.</summary>
        [Range(0.0f, 1.0f)]
        public float deepFoamDimmer = 1.0f;

        /// <summary>Scale used for rendering and the gizmo.</summary>
        internal Vector3 effectiveScale => scaleMode == DecalScaleMode.InheritFromHierarchy ? transform.lossyScale : Vector3.one;

        #endregion

        #region Material

        /// <summary>The resolution of the material's render in the decal atlas.</summary>
        [Tooltip("Resolution of the material's render in PURR's water decal atlas.")]
        public Vector2Int resolution = new Vector2Int(128, 128);

        /// <summary>When the material is rendered into the atlas again (On Load: when the decal is enabled; On Demand: RequestUpdate(); Realtime: every frame).</summary>
        [Tooltip("On Load: the material is rendered into the atlas when the decal is enabled. On Demand: on RequestUpdate(). Realtime: every frame (animated materials). The editor outside Play Mode renders every frame.")]
        public CustomRenderTextureUpdateMode updateMode = CustomRenderTextureUpdateMode.OnLoad;

        /// <summary>The decal's material (PURR/Water Decal, or a shader with a "WaterDecal" pass).</summary>
        [Tooltip("The decal's material: PURR/Water Decal, or a shader with a pass \"WaterDecal\" writing (deformation, surface foam, deep foam). Empty: PURR/Water Decal's circle.")]
        public Material material = null;

        internal int updateCount = 0;
        internal int renderedUpdateCount = -1;
        internal MaterialPropertyBlock mpb;

        /// <summary>Renders the material into the decal atlas again.</summary>
        public void RequestUpdate()
        {
            updateCount++;
        }

        /// <summary>Per-decal material properties (the decal then gets its own place in the atlas instead of sharing its material's).</summary>
        public void SetPropertyBlock(MaterialPropertyBlock properties)
        {
            mpb = properties;
            updateCount++;
        }

        /// <summary>The decal has a material property block (SetPropertyBlock).</summary>
        public bool HasPropertyBlock()
        {
            return mpb != null;
        }

        #endregion

        #region Instances

        static readonly List<PurrWaterDecal> s_Instances = new List<PurrWaterDecal>();

        /// <summary>The enabled water decals.</summary>
        public static IReadOnlyList<PurrWaterDecal> instances => s_Instances;

        void Reset()
        {
            regionSize = new Vector2(10f, 10f);
            resolution = new Vector2Int(256, 256);
            scaleMode = DecalScaleMode.InheritFromHierarchy;
            updateMode = CustomRenderTextureUpdateMode.OnLoad;
            amplitude = 2.0f;
            surfaceFoamDimmer = 1.0f;
            deepFoamDimmer = 1.0f;
            updateCount++;
        }

        void OnEnable()
        {
            if (!s_Instances.Contains(this))
                s_Instances.Add(this);
            if (updateMode == CustomRenderTextureUpdateMode.OnLoad)
                updateCount++;
        }

        void OnDisable()
        {
            s_Instances.Remove(this);
        }

        void OnValidate()
        {
            resolution = new Vector2Int(Mathf.Clamp(resolution.x, 8, 2048), Mathf.Clamp(resolution.y, 8, 2048));
            updateCount++;
        }

        #endregion

#if UNITY_EDITOR
        void OnDrawGizmosSelected()
        {
            Vector3 scale = effectiveScale;
            Gizmos.color = new Color(0.2f, 0.6f, 1f, 0.8f);
            Gizmos.matrix = Matrix4x4.TRS(transform.position, Quaternion.Euler(0f, transform.eulerAngles.y, 0f), Vector3.one);
            Gizmos.DrawWireCube(Vector3.zero, new Vector3(regionSize.x * Mathf.Abs(scale.x), 0f, regionSize.y * Mathf.Abs(scale.z)));
            Gizmos.DrawLine(Vector3.zero, new Vector3(0f, amplitude * scale.y, 0f));
            Gizmos.matrix = Matrix4x4.identity;
        }
#endif
    }
}
