using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    [CustomEditor(typeof(DepthOfField))]
    sealed class DepthOfFieldEditor : VolumeComponentEditor
    {
        SerializedDataParameter m_Mode;

        SerializedDataParameter m_GaussianStart;
        SerializedDataParameter m_GaussianEnd;
        SerializedDataParameter m_GaussianMaxRadius;
        SerializedDataParameter m_HighQualitySampling;

        SerializedDataParameter m_FocusDistance;
        SerializedDataParameter m_FocalLength;
        SerializedDataParameter m_Aperture;
        SerializedDataParameter m_BladeCount;
        SerializedDataParameter m_BladeCurvature;
        SerializedDataParameter m_BladeRotation;

        // PURR
        SerializedDataParameter m_PhysicalCamera;
        SerializedDataParameter m_FarMaxBlur;
        SerializedDataParameter m_NearMaxBlur;
        SerializedDataParameter m_FarSampleCount;
        SerializedDataParameter m_NearSampleCount;
        SerializedDataParameter m_FocusMode;
        SerializedDataParameter m_FocusDistanceMode;
        SerializedDataParameter m_NearFocusStart;
        SerializedDataParameter m_NearFocusEnd;
        SerializedDataParameter m_FarFocusStart;
        SerializedDataParameter m_FarFocusEnd;
        SerializedDataParameter m_LimitManualRangeNearBlur;
        SerializedDataParameter m_HighQualityFiltering;
        SerializedDataParameter m_Quality;

        public override void OnEnable()
        {
            var o = new PropertyFetcher<DepthOfField>(serializedObject);

            m_Mode = Unpack(o.Find(x => x.mode));
            m_GaussianStart = Unpack(o.Find(x => x.gaussianStart));
            m_GaussianEnd = Unpack(o.Find(x => x.gaussianEnd));
            m_GaussianMaxRadius = Unpack(o.Find(x => x.gaussianMaxRadius));
            m_HighQualitySampling = Unpack(o.Find(x => x.highQualitySampling));

            m_FocusDistance = Unpack(o.Find(x => x.focusDistance));
            m_FocalLength = Unpack(o.Find(x => x.focalLength));
            m_Aperture = Unpack(o.Find(x => x.aperture));
            m_BladeCount = Unpack(o.Find(x => x.bladeCount));
            m_BladeCurvature = Unpack(o.Find(x => x.bladeCurvature));
            m_BladeRotation = Unpack(o.Find(x => x.bladeRotation));

            m_PhysicalCamera = Unpack(o.Find(x => x.physicalCamera));
            m_FarMaxBlur = Unpack(o.Find(x => x.farMaxBlur));
            m_NearMaxBlur = Unpack(o.Find(x => x.nearMaxBlur));
            m_FarSampleCount = Unpack(o.Find(x => x.farSampleCount));
            m_NearSampleCount = Unpack(o.Find(x => x.nearSampleCount));
            m_FocusMode = Unpack(o.Find(x => x.focusMode));
            m_FocusDistanceMode = Unpack(o.Find(x => x.focusDistanceMode));
            m_NearFocusStart = Unpack(o.Find(x => x.nearFocusStart));
            m_NearFocusEnd = Unpack(o.Find(x => x.nearFocusEnd));
            m_FarFocusStart = Unpack(o.Find(x => x.farFocusStart));
            m_FarFocusEnd = Unpack(o.Find(x => x.farFocusEnd));
            m_LimitManualRangeNearBlur = Unpack(o.Find(x => x.limitManualRangeNearBlur));
            m_HighQualityFiltering = Unpack(o.Find(x => x.highQualityFiltering));
            m_Quality = Unpack(o.Find(x => x.quality));
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Mode);

            if (m_Mode.value.intValue == (int)DepthOfFieldMode.Gaussian)
            {
                PropertyField(m_GaussianStart, EditorGUIUtility.TrTextContent("Start"));
                PropertyField(m_GaussianEnd, EditorGUIUtility.TrTextContent("End"));
                PropertyField(m_GaussianMaxRadius, EditorGUIUtility.TrTextContent("Max Radius"));
                PropertyField(m_HighQualitySampling);
            }
            else if (m_Mode.value.intValue == (int)DepthOfFieldMode.Bokeh)
            {
                PropertyField(m_FocusDistance);
                PropertyField(m_FocalLength);
                PropertyField(m_Aperture);
                PropertyField(m_BladeCount);
                PropertyField(m_BladeCurvature);
                PropertyField(m_BladeRotation);
            }
            else if (m_Mode.value.intValue == (int)DepthOfFieldMode.PurrCinematic) // PURR
            {
                // HDRP's layout: focus mode, its focus settings, then the blur (quality preset or custom)
                PropertyField(m_FocusMode);
                bool manual = m_FocusMode.value.intValue == (int)DepthOfFieldFocusMode.Manual;
                PropertyField(m_PhysicalCamera);
                if (manual)
                {
                    PropertyField(m_NearFocusStart, EditorGUIUtility.TrTextContent("Near Focus Start"));
                    PropertyField(m_NearFocusEnd, EditorGUIUtility.TrTextContent("Near Focus End"));
                    PropertyField(m_FarFocusStart, EditorGUIUtility.TrTextContent("Far Focus Start"));
                    PropertyField(m_FarFocusEnd, EditorGUIUtility.TrTextContent("Far Focus End"));
                    PropertyField(m_LimitManualRangeNearBlur);
                }
                else
                {
                    if (m_PhysicalCamera.value.boolValue)
                        PropertyField(m_FocusDistanceMode);
                    PropertyField(m_FocusDistance);
                    PropertyField(m_FocalLength);
                    PropertyField(m_Aperture);
                }
                // the aperture's shape shapes the bokeh in both modes
                PropertyField(m_BladeCount);
                PropertyField(m_BladeCurvature);
                PropertyField(m_BladeRotation);

                PropertyField(m_Quality);
                if (m_Quality.value.intValue == (int)DepthOfFieldQuality.Custom)
                {
                    using (new IndentLevelScope())
                    {
                        PropertyField(m_FarMaxBlur, EditorGUIUtility.TrTextContent("Far Max Blur"));
                        PropertyField(m_NearMaxBlur, EditorGUIUtility.TrTextContent("Near Max Blur"));
                        PropertyField(m_FarSampleCount, EditorGUIUtility.TrTextContent("Far Samples"));
                        PropertyField(m_NearSampleCount, EditorGUIUtility.TrTextContent("Near Samples"));
                        PropertyField(m_HighQualityFiltering);
                    }
                }
            }
        }
    }
}
