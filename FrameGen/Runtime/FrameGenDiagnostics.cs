using System;
using System.Globalization;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace FrameGen
{
    // Диагностика входов FSR (для отладки качества генерации):
    //   -fg-pan <град/с>  детерминированный поворот главной камеры по рысканью поверх Cinemachine —
    //                     одинаковое движение в каждом прогоне, удобно сравнивать скриншоты и A/B;
    //   -fg-orbit <град/с> орбита камеры вокруг персонажа (объект с тегом Player) — как игрок крутит камеру мышью:
    //                     персонаж почти неподвижен на экране, фон едет; проверяет объектные векторы движения;
    //   -fg-diag-fps N    ограничить игру N кадрами/с (vSyncCount 0 + targetFrameRate) — как в медленном редакторе:
    //                     при низкой частоте камера за кадр уходит дальше, эффекты «вдоль движения» заметнее
    //   -fg-teleport x,y,z  поставить персонажа (тег Player) в точку при старте — проверки в нужной комнате
    //   -fg-diag-off blur,fog,ssr,ao,taa  выключить эффекты URP / PURR (Volume с наивысшим приоритетом / настройки камеры) —
    //                     поиск источника артефактов картинки (например, кромки по краям экрана)
    //   -fg-diag          раз в секунду читает с GPU копии глубины и векторов движения (то, что уходит в FSR)
    //                     и пишет в Player.log: сколько пикселей движется, медианный сдвиг в пикселях рендера
    //                     и ожидаемый сдвиг от поворота камеры. Нулевые или не того масштаба векторы видны сразу.
    [DefaultExecutionOrder(int.MaxValue)]  // после CinemachineBrain (он выставляет камеру в LateUpdate)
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
        static float m_lastPitchRate;  // град/с, > 0 — камера поворачивается вверх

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
                    diag = true;  // наклон разбирается в Start (тот же ключ), здесь достаточно включить компонент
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

        // CharacterController перезаписывает позицию — выключаем его на время переноса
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
                Debug.Log($"[FrameGen diag] персонаж перенесён в {target.Value}");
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
            volume.priority      = 20000f;  // поверх всего, включая переопределение motion blur пакета
            volume.sharedProfile = profile;
            Debug.Log("[FrameGen diag] выключено: " + string.Join(",", m_off));
        }

        // TAA — настройка камеры, не Volume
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
            }  // несколько кадров подряд: контроллер персонажа может вернуть позицию
            Requested(out m_panDegPerSec, out m_orbitDegPerSec, out m_diag);
            // -fg-pitch <град/с>: камера плавно смотрит вверх (проверка знака вертикальной компоненты векторов)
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
                // Cinemachine каждый кадр ставит камеру заново — добавляем накопленный угол поверх
                m_yaw += m_panDegPerSec * Time.deltaTime;
                cam.transform.rotation = Quaternion.AngleAxis(m_yaw, Vector3.up) * cam.transform.rotation;
            }
            if (cam != null && m_pitchDegPerSec != 0f)
            {
                // Качание вверх-вниз (синус), чтобы камера не ушла в небо; знак скорости виден в логе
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
                    // Поверх позиции Cinemachine: поворот вокруг вертикали через персонажа (накопленный угол)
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
            // Ожидаемый горизонтальный сдвиг от чистого поворота (пиксели рендера за кадр), в центре экрана
            float expected = m_panDegPerSec != 0f ? Mathf.Abs(m_panDegPerSec / fps) / hfov * c.width : 0f;
            int   w = c.width, h = c.height;

            // Чтение запрашивает сам custom pass в своём command buffer (надёжнее, чем вне потока команд)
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
            // Выборка по сетке 64x36 — хватает для медиан и не грузит главный поток
            const int gx = 64, gy = 36;
            var absX = new float[gx * gy];
            var absY = new float[gx * gy];
            int moving = 0, n = 0, sky = 0;
            var centre = new System.Collections.Generic.List<float>();  // персонаж: центр экрана по X, 35–85% по Y
            float dMin = float.MaxValue, dMax = float.MinValue, sumX = 0f, sumY = 0f;
            for (int j = 0; j < gy; ++j)
            for (int i = 0; i < gx; ++i)
            {
                int x = (i * 2 + 1) * w / (gx * 2), y = (j * 2 + 1) * h / (gy * 2);
                int idx = y * w + x;
                float mx = Mathf.HalfToFloat(mv[idx * 2]) * w;      // UV -> пиксели рендера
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
