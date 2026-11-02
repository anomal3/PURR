using System;
using System.Collections.Generic;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR: recording with accumulation (HDRP's HDRenderPipeline.BeginRecording / PrepareNewSubFrame / EndRecording, as a
    /// static API). A final frame is the average of several sub-frames rendered one after another: while recording, the game
    /// time of a sub-frame is a share of the frame's time (Time.captureDeltaTime and fixedDeltaTime divided by the sub-frame
    /// count), and with a shutter interval the sub-frames are weighted by a virtual shutter (motion blur); without one they
    /// are equal (anti-aliasing, path tracing's samples). The caller moves the camera and the world between sub-frames;
    /// <see cref="PurrPathTracingPass"/> averages what the camera renders (PurrAccumulation.compute) and the average holds until
    /// the next sequence starts. Works for cameras of the Game type; needs post-processing enabled on the camera.
    /// </summary>
    public static class PurrRecording
    {
        // accumulation modes of a camera's sequence
        internal const int ModeNone = 0, ModeRecording = 1, ModeProgressive = 2;

        /// <summary>The frame to accumulate, from <see cref="NextFrame"/>.</summary>
        internal struct Frame
        {
            public float weight;   // this frame's share of the average (0: none)
            public float total;    // the sum of the shares with this frame (the average's divisor)
            public int iteration;  // index of the frame in its sequence (path tracing: the sample's seed)
            public bool keep;      // continue the sum of the previous frames (false: start over)
            public bool hold;      // the sequence is complete: the average holds, nothing is added
        }

        sealed class CameraState
        {
            public int generation = -1, mode, iteration;
            public float total;
            public ulong key;

            public void Reset()
            {
                iteration = 0;
                total = 0f;
            }
        }

        static readonly Dictionary<Camera, CameraState> s_States = new Dictionary<Camera, CameraState>();
        static readonly List<Camera> s_Dead = new List<Camera>();
        static bool s_Recording, s_TimeScaleSaved;
        static int s_Samples = 1, s_Generation;
        static float s_ShutterInterval, s_ShutterFullyOpen, s_ShutterBeginsClosing = 1f;
        static float s_OriginalCaptureDeltaTime, s_OriginalFixedDeltaTime, s_OriginalTimeScale;

        /// <summary>A recording session is in progress.</summary>
        public static bool isRecording => s_Recording;

        /// <summary>The sub-frames of each recorded frame (the accumulation's length).</summary>
        public static int subFrameCount => s_Samples;

        /// <summary>The virtual shutter's open time, as a fraction of the frame (0: no motion blur).</summary>
        public static float shutterInterval => s_ShutterInterval;

        /// <summary>
        /// Starts a recording session: each final frame is an accumulation of `samples` sub-frames. shutterInterval: how long the
        /// virtual shutter stays open, 0..1 of the frame (motion blur; 0: none). shutterFullyOpen and shutterBeginsClosing: when the
        /// shutter reaches full opening and starts closing, 0..1 of the open interval (linear ramps, HDRP's defaults).
        /// </summary>
        public static void BeginRecording(int samples, float shutterInterval, float shutterFullyOpen = 0f, float shutterBeginsClosing = 1f)
        {
            // a second Begin while recording keeps the original time values
            if (!s_Recording)
            {
                s_OriginalCaptureDeltaTime = Time.captureDeltaTime;
                s_OriginalFixedDeltaTime = Time.fixedDeltaTime;
            }
            s_Samples = Mathf.Max(1, samples);
            s_ShutterInterval = s_Samples > 1 ? Mathf.Clamp01(shutterInterval) : 0f;
            s_ShutterFullyOpen = Mathf.Clamp01(shutterFullyOpen);
            s_ShutterBeginsClosing = Mathf.Clamp01(shutterBeginsClosing);
            s_Recording = true;
            s_Generation++;

            if (s_ShutterInterval > 0f)
            {
                Time.captureDeltaTime = s_OriginalCaptureDeltaTime / s_Samples;
                Time.fixedDeltaTime = s_OriginalFixedDeltaTime / s_Samples; // physics steps with the sub-frames
            }
            else
            {
                Time.captureDeltaTime = 0f;
                Time.fixedDeltaTime = 0f;
            }
        }

        /// <summary>
        /// Call before rendering each sub-frame: starts the next frame's sequence once the last one is complete, and (without
        /// motion blur) freezes the game time on all but the last sub-frame, so the sub-frames show one moment.
        /// </summary>
        public static void PrepareNewSubFrame()
        {
            if (!s_Recording)
                return;
            int maxIteration = 0;
            foreach (var state in LiveStates())
                if (state.mode == ModeRecording)
                    maxIteration = Math.Max(maxIteration, state.iteration);

            if (s_ShutterInterval == 0f)
            {
                if (maxIteration == s_Samples - 1)
                {
                    Time.captureDeltaTime = s_OriginalCaptureDeltaTime;
                    Time.fixedDeltaTime = s_OriginalFixedDeltaTime;
                    if (s_TimeScaleSaved)
                        Time.timeScale = s_OriginalTimeScale;
                }
                else
                {
                    // the time scale is saved here: the caller may have set it to 0 before Begin
                    if (!s_TimeScaleSaved)
                    {
                        s_OriginalTimeScale = Time.timeScale;
                        s_TimeScaleSaved = true;
                    }
                    Time.captureDeltaTime = 0f;
                    Time.fixedDeltaTime = 0f;
                    Time.timeScale = 0f;
                }
            }

            if (maxIteration >= s_Samples)
            {
                foreach (var state in LiveStates())
                    if (state.mode == ModeRecording)
                        state.Reset();
            }
        }

        /// <summary>Ends the recording session and gives the game time back.</summary>
        public static void EndRecording()
        {
            s_Recording = false;
            Time.captureDeltaTime = s_OriginalCaptureDeltaTime;
            Time.fixedDeltaTime = s_OriginalFixedDeltaTime;
            if (s_TimeScaleSaved)
            {
                Time.timeScale = s_OriginalTimeScale;
                s_TimeScaleSaved = false;
            }
        }

        /// <summary>Forgets a camera's sum (its render targets were reallocated).</summary>
        internal static void ResetCamera(Camera camera)
        {
            if (camera != null && s_States.TryGetValue(camera, out var state))
                state.Reset();
        }

        /// <summary>
        /// The next frame of a camera's accumulation: recording while a session runs, else progressive (path tracing: one sample
        /// per frame up to progressiveSamples, restarted when `key` - the view and the lights - changes). False: nothing accumulates.
        /// </summary>
        internal static bool NextFrame(Camera camera, bool progressive, int progressiveSamples, ulong key, out Frame frame)
        {
            frame = default;
            int mode = s_Recording ? ModeRecording : progressive ? ModeProgressive : ModeNone;
            if (mode == ModeNone || camera == null)
                return false;

            var state = StateOf(camera);
            if (state.generation != s_Generation || state.mode != mode || (mode == ModeProgressive && state.key != key))
            {
                state.Reset();
                state.generation = s_Generation;
                state.mode = mode;
                state.key = key;
            }

            int limit = mode == ModeRecording ? s_Samples : Mathf.Max(1, progressiveSamples);
            frame.iteration = state.iteration;
            if (state.iteration >= limit)
            {
                frame.hold = true;
                frame.keep = true;
                frame.total = state.total;
                return true;
            }

            float time = (float)state.iteration / limit;
            frame.weight = mode == ModeRecording && s_ShutterInterval > 0f ? ShutterProfile(time) : 1f;
            frame.keep = state.iteration > 0;
            state.total += frame.weight;
            state.iteration++;
            frame.total = state.total;
            return true;
        }

        // weight of a sub-frame at `time` (0..1 of the frame) under the virtual shutter (HDRP's SubFrameManager.ShutterProfile)
        static float ShutterProfile(float time)
        {
            if (time > s_ShutterInterval)
                return 0f;
            time /= s_ShutterInterval;
            if (time < s_ShutterFullyOpen)
                return time / s_ShutterFullyOpen;
            if (time > s_ShutterBeginsClosing)
            {
                float closingSlope = 1f / (1f - s_ShutterBeginsClosing);
                return Mathf.Max(0f, 1f - closingSlope * (time - s_ShutterBeginsClosing));
            }
            return 1f;
        }

        static CameraState StateOf(Camera camera)
        {
            if (!s_States.TryGetValue(camera, out var state))
            {
                s_Dead.Clear();
                foreach (var kv in s_States)
                    if (kv.Key == null)
                        s_Dead.Add(kv.Key);
                foreach (var dead in s_Dead)
                    s_States.Remove(dead);
                s_States[camera] = state = new CameraState();
            }
            return state;
        }

        static IEnumerable<CameraState> LiveStates()
        {
            foreach (var kv in s_States)
                if (kv.Key != null && kv.Value.generation == s_Generation)
                    yield return kv.Value;
        }
    }
}
