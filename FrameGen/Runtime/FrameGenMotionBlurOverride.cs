using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace FrameGen
{
    // Motion blur URP на время генерации кадров (FrameGenProfile.motionBlur).
    //
    // Глобальный Volume с наивысшим приоритетом, в профиле переопределена только интенсивность MotionBlur = 0.
    // Смешивание Volume линейное: с весом w итог = intensity сцены * (1 - w). Вес 0.5 — половина размытия
    // сцены (длина размытия под вдвое более частые кадры на экране), вес 1 — выключено, 0 — как в сцене.
    // Остальные параметры motion blur (качество, max velocity) не трогаются.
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
            m_volume.priority = 10000f;  // поверх любых Volume сцены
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
