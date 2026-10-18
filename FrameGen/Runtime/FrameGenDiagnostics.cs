using System;
using System.Globalization;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace FrameGen
{
    // FSR input diagnostics (for debugging generation quality):
    //   -fg-pan <deg/s>   deterministic yaw rotation of the main camera on top of Cinemachine:
    //                     identical motion in every run, handy for comparing screenshots and A/B;
    //   -fg-orbit <deg/s> camera orbit around the character (object tagged Player), like a player turning the camera with the mouse:
    //                     the character is almost still on screen while the background moves; checks per-object motion vectors;
    //   -fg-diag-fps N    cap the game at N frames/s (vSyncCount 0 + targetFrameRate), like a slow Editor:
    //                     at a low rate the camera moves further per frame, so "along the motion" artefacts are more visible
    //   -fg-teleport x,y,z  place the character (tag Player) at a point on start, for checks in a specific room
    //   -fg-diag-off blur,fog,ssr,ao,taa  disable URP / PURR effects (highest-priority Volume / camera settings),
    //                     to find the source of image artefacts (for example, fringes at the screen edges)
    //   -fg-diag          once a second reads back from the GPU the depth and motion vector copies (what goes to FSR)
    //                     and writes to Player.log: how many pixels move, the median shift in render pixels
    //                     and the expected shift from the camera rotation. Zero or wrongly scaled vectors show up at once.
    [DefaultExecutionOrder(int.MaxValue)]  // after CinemachineBrain (it positions the camera in LateUpdate)
    internal sealed class FrameGenDiagnostics : MonoBehaviour
    {
        float m_panDegPerSec;
        float m_orbitDegPerSec;
        float m_orbit;
        float m_pitchDegPerSec;
        float m_pitch;
        Transform m_player;
        bool  m_diag;
        float m_yaw;
        float m_nextDiag = 3f;
        bool  m_pending;
        float m_lastPitchAngle;
        static float m_lastPitchRate;  // deg/s, > 0 means the camera is turning up

        internal static bool Requested(out float pan, out bool diag) => Requested(out pan, out _, out diag);

        internal static bool Requested(out float pan, out float orbit, out bool diag)
        {
            pan   = 0f;
            orbit = 0f;
            diag  = false;
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i < args.Length; ++i)
            {
                if (args[i].Equals("-fg-diag", StringComparison.OrdinalIgnoreCase))
                    diag = true;
                else if (args[i].Equals("-fg-pan", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out pan);
                else if (args[i].Equals("-fg-pitch", StringComparison.OrdinalIgnoreCase))
                    diag = true;  // the pitch is parsed in Start (same argument); here it is enough to enable the component
                else if (args[i].Equals("-fg-orbit", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                    float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out orbit);
            }
            return diag || pan != 0f || orbit != 0f || DisabledEffects().Length > 0 || TeleportTarget().HasValue ||
                   DiagFps() > 0;
        }

        static string[] DisabledEffects()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-diag-off", StringComparison.OrdinalIgnoreCase))
                    return args[i + 1].ToLowerInvariant().Split(',');
            return Array.Empty<string>();
        }

        static Vector3? TeleportTarget()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-teleport", StringComparison.OrdinalIgnoreCase))
                {
                    string[] p = args[i + 1].Split(',');
                    if (p.Length == 3 &&
                        float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x) &&
                        float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y) &&
                        float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                        return new Vector3(x, y, z);
                }
            return null;
        }

        static int DiagFps()
        {
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-diag-fps", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(args[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int fps))
                    return fps;
            return 0;
        }

        int m_teleportFrames = -1;

        // CharacterController overwrites the position, so it is disabled while teleporting
        void Teleport()
        {
            Vector3? target = TeleportTarget();
            if (!target.HasValue || m_teleportFrames < 0)
                return;
            var player = GameObject.FindWithTag("Player");
            if (player == null)
                return;
            var cc = player.GetComponent<CharacterController>();
            if (cc != null)
                cc.enabled = false;
            player.transform.position = target.Value;
            if (cc != null)
                cc.enabled = true;
            if (--m_teleportFrames < 0)
                Debug.Log($"[FrameGen diag] character teleported to {target.Value}");
        }

        string[] m_off = Array.Empty<string>();
        bool     m_cameraOffApplied;

        void ApplyDisabledEffects()
        {
            m_off = DisabledEffects();
            if (m_off.Length == 0)
                return;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            if (Array.IndexOf(m_off, "blur") >= 0)
                profile.Add<UnityEngine.Rendering.Universal.MotionBlur>(false).intensity.Override(0f);
            if (Array.IndexOf(m_off, "fog") >= 0)
                profile.Add<UnityEngine.Rendering.Universal.PurrFog>(false).volumetricFog.Override(false);
            if (Array.IndexOf(m_off, "ssr") >= 0)
                profile.Add<UnityEngine.Rendering.Universal.PurrReflections>(false).enable.Override(false);
            if (Array.IndexOf(m_off, "ao") >= 0)
                profile.Add<UnityEngine.Rendering.Universal.PurrHbao>(false).enable.Override(false);
            var go = new GameObject("FrameGen.DiagOff");
            go.transform.SetParent(transform, false);
            var volume = go.AddComponent<Volume>();
            volume.isGlobal      = true;
            volume.priority      = 20000f;  // above everything, including the package's motion blur override
            volume.sharedProfile = profile;
            Debug.Log("[FrameGen diag] disabled: " + string.Join(",", m_off));
        }

        // TAA is a camera setting, not a Volume
        void ApplyCameraOff(Camera cam)
        {
            if (m_cameraOffApplied || m_off.Length == 0 || cam == null)
                return;
            var data = cam.GetComponent<UnityEngine.Rendering.Universal.UniversalAdditionalCameraData>();
            if (data == null)
                return;
            m_cameraOffApplied = true;
            if (Array.IndexOf(m_off, "taa") >= 0)
                data.antialiasing = UnityEngine.Rendering.Universal.AntialiasingMode.None;
        }

        void Start()
        {
            ApplyDisabledEffects();
            if (TeleportTarget().HasValue)
                m_teleportFrames = 5;
            int diagFps = DiagFps();
            if (diagFps > 0)
            {
                QualitySettings.vSyncCount  = 0;
                Application.targetFrameRate = diagFps;
            }  // several frames in a row: the character controller may restore the position
            Requested(out m_panDegPerSec, out m_orbitDegPerSec, out m_diag);
            // -fg-pitch <deg/s>: the camera smoothly looks up (checks the sign of the vertical vector component)
            string[] args = FrameGenSettings.CommandLineArgs();
            for (int i = 0; i + 1 < args.Length; ++i)
                if (args[i].Equals("-fg-pitch", StringComparison.OrdinalIgnoreCase))
                    float.TryParse(args[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out m_pitchDegPerSec);
        }

        void LateUpdate()
        {
            Camera cam = FrameGenCapture.TargetCamera != null ? FrameGenCapture.TargetCamera : Camera.main;
            ApplyCameraOff(cam);
            Teleport();
            if (cam != null && m_panDegPerSec != 0f)
            {
                // Cinemachine repositions the camera every frame, so the accumulated angle is applied on top
                m_yaw += m_panDegPerSec * Time.deltaTime;
                cam.transform.rotation = Quaternion.AngleAxis(m_yaw, Vector3.up) * cam.transform.rotation;
            }
            if (cam != null && m_pitchDegPerSec != 0f)
            {
                // Up-and-down swing (sine) so the camera does not end up pointing at the sky; the rate sign is shown in the log
                m_pitch += Time.deltaTime;
                float angle = Mathf.Sin(m_pitch * m_pitchDegPerSec / 20f) * 20f;
                cam.transform.rotation = cam.transform.rotation * Quaternion.AngleAxis(-angle, Vector3.right);
                m_lastPitchRate = (angle - m_lastPitchAngle) / Mathf.Max(Time.deltaTime, 1e-4f);
                m_lastPitchAngle = angle;
            }
            if (cam != null && m_orbitDegPerSec != 0f)
            {
                if (m_player == null)
                {
                    var go = GameObject.FindWithTag("Player");
                    m_player = go != null ? go.transform : null;
                }
                if (m_player != null)
                {
                    // On top of the Cinemachine position: rotation around the vertical axis through the character (accumulated angle)
                    m_orbit += m_orbitDegPerSec * Time.deltaTime;
                    cam.transform.RotateAround(m_player.position + Vector3.up * 1.4f, Vector3.up, m_orbit);
                }
            }

            if (!m_diag || m_pending || Time.unscaledTime < m_nextDiag || FrameGenCapture.Instance == null)
                return;
            var c = FrameGenCapture.Instance.Pass != null ? FrameGenCapture.Instance.Pass.LastCapture : default;
            if (!c.valid || c.motionTexture == null || c.depthTexture == null)
                return;

            m_nextDiag = Time.unscaledTime + 1f;
            m_pending  = true;
            float fps  = 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f);
            float hfov = Camera.VerticalToHorizontalFieldOfView(cam.fieldOfView, cam.aspect);
            // Expected horizontal shift from pure rotation (render pixels per frame), at the screen centre
            float expected = m_panDegPerSec != 0f ? Mathf.Abs(m_panDegPerSec / fps) / hfov * c.width : 0f;
            int   w = c.width, h = c.height;

            // The readback is requested by the pass itself in its command buffer (more reliable than outside the command stream)
            NativeArray<ushort> mvData = default;
            bool mvOk = false;
            FrameGenInputsPass.DiagMotionCallback = r =>
            {
                mvOk = !r.hasError;
                if (mvOk)
                    mvData = new NativeArray<ushort>(r.GetData<ushort>(), Allocator.Persistent);
            };
            FrameGenInputsPass.DiagDepthCallback = r =>
            {
                m_pending = false;
                if (!mvOk || r.hasError)
                {
                    Debug.LogWarning($"[FrameGen diag] readback failed (mv ok {mvOk}, depth error {r.hasError})");
                }
                else
                {
                    Report(mvData, r.GetData<float>(), w, h, expected, fps);
                }
                if (mvData.IsCreated)
                    mvData.Dispose();
            };
        }

        static void Report(NativeArray<ushort> mv, NativeArray<float> depth, int w, int h, float expected, float fps)
        {
            // Sampling on a 64x36 grid: enough for medians without loading the main thread
            const int gx = 64, gy = 36;
            var absX = new float[gx * gy];
            var absY = new float[gx * gy];
            int moving = 0, n = 0, sky = 0;
            var centre = new System.Collections.Generic.List<float>();  // character: screen centre on X, 35–85% on Y
            float dMin = float.MaxValue, dMax = float.MinValue, sumX = 0f, sumY = 0f;
            for (int j = 0; j < gy; ++j)
            for (int i = 0; i < gx; ++i)
            {
                int x = (i * 2 + 1) * w / (gx * 2), y = (j * 2 + 1) * h / (gy * 2);
                int idx = y * w + x;
                float mx = Mathf.HalfToFloat(mv[idx * 2]) * w;      // UV -> render pixels
                float my = Mathf.HalfToFloat(mv[idx * 2 + 1]) * h;
                float d  = depth[idx];
                absX[n] = Mathf.Abs(mx);
                absY[n] = Mathf.Abs(my);
                sumX += mx;
                sumY += my;
                if (absX[n] > 0.25f || absY[n] > 0.25f) moving++;
                if (d <= 0f) sky++;
                if (i >= gx * 44 / 100 && i < gx * 56 / 100 && j >= gy * 35 / 100 && j < gy * 85 / 100 && d > 0f)
                    centre.Add(Mathf.Sqrt(mx * mx + my * my));
                dMin = Mathf.Min(dMin, d);
                dMax = Mathf.Max(dMax, d);
                n++;
            }
            Array.Sort(absX);
            Array.Sort(absY);
            centre.Sort();
            float centreMedian = centre.Count > 0 ? centre[centre.Count / 2] : -1f;
            Debug.Log(string.Format(CultureInfo.InvariantCulture,
                "[FrameGen diag] {0}x{1} @{2:F0} fps  MV: moving {3:P0}, |x| median {4:F2}px max {5:F2}px, " +
                "|y| median {6:F2}px, mean x {7:F2}px (expected pan {8:F2}px)  centre |mv| median {12:F2}px ({13} samples)  " +
                "depth {9:F4}..{10:F4} sky(0) {11:P0}  mean y {14:F2}px (camera pitch rate {15:F1} deg/s, >0 = up)",
                w, h, fps, moving / (float)n, absX[n / 2], absX[n - 1], absY[n / 2], sumX / n, expected, dMin, dMax,
                sky / (float)n, centreMedian, centre.Count, sumY / n, m_lastPitchRate));
        }
    }
}
