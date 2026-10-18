using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FrameGen
{
    // URP motion blur while frame generation is active (FrameGenProfile.motionBlur).
    //
    // A global Volume with the highest priority whose profile overrides only the MotionBlur intensity = 0.
    // Volume blending is linear: with weight w the result = scene intensity * (1 - w). Weight 0.5 gives half the scene's
    // blur (blur length suited to twice as many frames on screen), weight 1 disables it, 0 keeps the scene's value.
    // Other motion blur parameters (quality, max velocity) are left untouched.
    internal sealed class FrameGenMotionBlurOverride
    {
        readonly GameObject    m_go;
        readonly Volume        m_volume;
        readonly VolumeProfile m_profile;

        internal FrameGenMotionBlurOverride(Transform parent)
        {
            m_go = new GameObject("FrameGen.MotionBlur");
            m_go.transform.SetParent(parent, false);
            m_profile      = ScriptableObject.CreateInstance<VolumeProfile>();
            m_profile.name = "FrameGen.MotionBlur";
            var blur       = m_profile.Add<MotionBlur>(false);
            blur.intensity.Override(0f);

            m_volume          = m_go.AddComponent<Volume>();
            m_volume.isGlobal = true;
            m_volume.priority = 10000f;  // above any Volume in the scene
            m_volume.weight   = 0f;
            m_volume.sharedProfile = m_profile;
        }

        internal float Weight => m_volume != null ? m_volume.weight : 0f;

        internal void Update(bool generating, FrameGenMotionBlur mode)
        {
            if (m_volume == null)
                return;
            float w = !generating ? 0f : mode == FrameGenMotionBlur.Off ? 1f : mode == FrameGenMotionBlur.Half ? 0.5f : 0f;
            if (!Mathf.Approximately(m_volume.weight, w))
                m_volume.weight = w;
            m_volume.enabled = w > 0f;
        }

        internal void Destroy()
        {
            if (m_go != null)
                Object.Destroy(m_go);
            if (m_profile != null)
                Object.Destroy(m_profile);
        }
    }
}
