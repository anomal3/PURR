#if VGEO_SAMPLE_CINEMACHINE
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace VGeo.Samples.QuarryScene
{
    /// <summary>
    /// Cinematic mode of the sample (C): a Cinemachine camera with a physical lens drives the main camera. It follows
    /// the operator target that the fly camera (or the flythrough) moves with damping and a mild handheld shake, focuses
    /// on the screen centre (SampleAutoFocusPass: Cinemachine's focus shader on HDRP's depth buffer, read back
    /// asynchronously - CinemachineAutoFocus's own readback stalls the CPU every frame) and blends in the cinematic volume
    /// (PHRR's depth of field, vignette, film grain). Mouse wheel: focal length, [ and ]: aperture, F: hold / release the focus,
    /// L: 2.39:1 letterbox.
    /// </summary>
    public sealed class SampleCinematicCamera : MonoBehaviour
    {
        public CinemachineCamera cinematicCamera;
        public Transform operatorTarget;
        public Volume cinematicVolume;
        public float focalLength = 35f;    // mm
        public float aperture = 2.8f;      // f-number
        public bool letterbox;

        /// <summary>Focus distance set by a script, like a focus puller (null: auto focus, or held with F).</summary>
        [System.NonSerialized] public float? focusOverride;

        static readonly float[] k_Stops = { 1.4f, 2f, 2.8f, 4f, 5.6f, 8f, 11f, 16f, 22f };

        Camera m_Camera;
        CinemachineBrain m_Brain;
        CinemachineAutoFocus m_AutoFocus;
        CustomPassVolume m_FocusVolume;
        SampleAutoFocusPass m_FocusPass;
        float m_AutoFocusDistance = 10f, m_FocusDamping = 0.35f;
        SampleFlyCamera m_Fly;
        SampleCameraPath m_Path;
        bool m_Active, m_SavedPhysical, m_Hold;
        float m_SavedFov, m_Weight, m_HeldFocus;

        public bool Active => m_Active;

        void Awake()
        {
            m_Camera = GetComponent<Camera>();
            m_Brain = GetComponent<CinemachineBrain>();
            m_Fly = GetComponent<SampleFlyCamera>();
            m_Path = FindAnyObjectByType<SampleCameraPath>();
            if (cinematicCamera != null)
            {
                m_AutoFocus = cinematicCamera.GetComponent<CinemachineAutoFocus>();
                cinematicCamera.gameObject.SetActive(false);
            }
            if (m_AutoFocus != null)
            {
                // the extension keeps its settings and compute shader; the focus itself comes from SampleAutoFocusPass
                var shader = typeof(CinemachineAutoFocus).GetField("m_ComputeShader", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(m_AutoFocus) as ComputeShader;
                m_FocusDamping = Mathf.Max(0.01f, m_AutoFocus.Damping);
                m_AutoFocus.FocusTarget = CinemachineAutoFocus.FocusTrackingMode.None;
                if (shader != null)
                {
                    m_FocusVolume = gameObject.AddComponent<CustomPassVolume>();
                    m_FocusVolume.hideFlags = HideFlags.DontSave;
                    m_FocusVolume.isGlobal = true;
                    m_FocusVolume.injectionPoint = CustomPassInjectionPoint.AfterOpaqueDepthAndNormal;
                    m_FocusVolume.targetCamera = m_Camera;
                    m_FocusPass = (SampleAutoFocusPass)m_FocusVolume.AddPassOfType<SampleAutoFocusPass>();
                    m_FocusPass.shader = shader;
                    m_FocusPass.targetCamera = m_Camera;
                    m_FocusPass.radius = m_AutoFocus.AutoDetectionRadius;
                    m_FocusVolume.enabled = false;
                }
            }
            if (m_Brain != null)
            {
                m_Brain.enabled = false;
                var mode = m_Brain.LensModeOverride; // the physical lens of the Cinemachine camera reaches the Unity camera
                mode.Enabled = true;
                m_Brain.LensModeOverride = mode;
            }
            if (cinematicVolume != null)
                cinematicVolume.weight = 0f;
        }

        void OnDisable()
        {
            SetActive(false);
            SampleHud.statusLine = null;
            SampleHud.keyHint = null;
        }

        public void SetActive(bool on)
        {
            if (on == m_Active || cinematicCamera == null || m_Brain == null || operatorTarget == null)
                return;
            m_Active = on;
            if (on)
            {
                m_SavedFov = m_Camera.fieldOfView;
                m_SavedPhysical = m_Camera.usePhysicalProperties;
                m_AutoFocusDistance = m_Camera.usePhysicalProperties ? m_Camera.focusDistance : 10f;
                if (m_FocusPass != null)
                    m_FocusPass.computed = -1f;
                operatorTarget.SetPositionAndRotation(transform.position, transform.rotation);
                cinematicCamera.transform.SetPositionAndRotation(transform.position, transform.rotation);
                ApplyLens();
                cinematicCamera.gameObject.SetActive(true);
                cinematicCamera.PreviousStateIsValid = false; // start at the operator, no damping from an old pose
                m_Brain.enabled = true;
                if (m_Fly != null)
                {
                    m_Fly.driven = operatorTarget;
                    m_Fly.wheelChangesSpeed = false;
                    m_Fly.Sync();
                }
                if (m_Path != null)
                    m_Path.driven = operatorTarget;
            }
            else
            {
                m_Brain.enabled = false;
                cinematicCamera.gameObject.SetActive(false);
                if (m_FocusVolume != null)
                    m_FocusVolume.enabled = false;
                m_Camera.usePhysicalProperties = m_SavedPhysical;
                m_Camera.fieldOfView = m_SavedFov;
                if (m_Fly != null)
                {
                    m_Fly.driven = null;
                    m_Fly.wheelChangesSpeed = true;
                    m_Fly.Sync();
                }
                if (m_Path != null)
                    m_Path.driven = null;
            }
        }

        bool AutoFocus => m_FocusPass != null && !m_Hold && !focusOverride.HasValue;

        void ApplyLens()
        {
            var lens = cinematicCamera.Lens;
            lens.ModeOverride = LensSettings.OverrideModes.Physical;
            lens.FieldOfView = Camera.FocalLengthToFieldOfView(focalLength, lens.PhysicalProperties.SensorSize.y);
            lens.PhysicalProperties.Aperture = aperture;
            bool auto = AutoFocus;
            if (auto && m_FocusPass.computed > 0f)
            {
                // Cinemachine's damping (1 % left after the damping time)
                float k = 1f - Mathf.Exp(-4.605f * Time.deltaTime / m_FocusDamping);
                m_AutoFocusDistance = Mathf.Lerp(m_AutoFocusDistance, m_FocusPass.computed, k);
            }
            else if (!auto)
                m_AutoFocusDistance = focusOverride ?? m_HeldFocus;
            lens.PhysicalProperties.FocusDistance = m_AutoFocusDistance;
            if (m_FocusPass != null)
            {
                m_FocusPass.current = m_AutoFocusDistance;
                m_FocusVolume.enabled = m_Active && auto;
            }
            cinematicCamera.Lens = lens;
        }

        static float Stop(float current, int step)
        {
            int i = 0;
            while (i < k_Stops.Length - 1 && k_Stops[i] < current - 0.01f)
                i++;
            return k_Stops[Mathf.Clamp(i + step, 0, k_Stops.Length - 1)];
        }

        void Update()
        {
            if (SampleInput.Pressed('c'))
                SetActive(!m_Active);
            if (m_Active)
            {
                float wheel = SampleInput.Scroll();
                if (wheel != 0f)
                    focalLength = Mathf.Clamp(focalLength * Mathf.Pow(1.12f, wheel), 14f, 200f);
                if (SampleInput.Pressed('['))
                    aperture = Stop(aperture, -1);
                if (SampleInput.Pressed(']'))
                    aperture = Stop(aperture, 1);
                if (SampleInput.Pressed('l'))
                    letterbox = !letterbox;
                if (SampleInput.Pressed('f'))
                {
                    // hold: the lens keeps the distance the auto focus has reached
                    m_Hold = !m_Hold;
                    m_HeldFocus = m_Camera.focusDistance;
                }
                ApplyLens();
            }

            // the cinematic look fades in and out with the mode
            m_Weight = Mathf.MoveTowards(m_Weight, m_Active ? 1f : 0f, Time.unscaledDeltaTime * 4f);
            if (cinematicVolume != null)
                cinematicVolume.weight = m_Weight;
            SampleHud.keyHint = m_Active ? null : ", C cinematic";
            SampleHud.statusLine = m_Active
                ? $"<b>Cinematic</b> (Cinemachine): {focalLength:F0} mm  f/{aperture:0.#}  focus {m_Camera.focusDistance:F1} m {(AutoFocus ? "auto" : focusOverride.HasValue ? "scripted" : "held")}\n" +
                  "wheel focal length, [ ] aperture, F hold focus, L letterbox, C exit"
                : null;
        }

        void OnGUI()
        {
            if (!m_Active || !letterbox)
                return;
            GUI.depth = 10; // under the overlay
            float bar = 0.5f * (Screen.height - Screen.width / 2.39f);
            if (bar <= 0f)
                return;
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, bar), Texture2D.blackTexture);
            GUI.DrawTexture(new Rect(0f, Screen.height - bar, Screen.width, bar), Texture2D.blackTexture);
        }
    }
}
#endif
