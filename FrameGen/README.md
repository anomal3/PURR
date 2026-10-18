# FrameGen in PURR - AMD FSR 3.1 frame generation

FrameGen (the `com.framegen.fsr3` package of D:/UnityGithub/FrameGen, 0.8.0, built for HDRP) merged into PURR as this
folder - the native plugin and its C# runtime as they were, the HDRP side replaced by URP's:

* `Runtime/FrameGenCapture.cs`: `FrameGenInputsPass` is a URP `ScriptableRenderPass` the runtime enqueues into the main
  camera's renderer from `beginCameraRendering` (BeforeRenderingPostProcessing, render resolution). A compute shader
  (`Resources/FrameGenCopyInputs.compute`) copies `_CameraDepthTexture` (reversed-Z) and URP's motion vectors into
  persistent R32F / RG16F textures, rows flipped as in the HDRP version. URP's TAA jitter comes from the camera's matrices
  (`UniversalCameraData.GetProjectionMatrix()` against `Camera.projectionMatrix`); URP translates clip space by +j where
  HDRP shifts the frustum by +j, so the jitter handed to FSR is (+x, -y) instead of HDRP's (-x, +y). Motion vector scale
  (-width, +height) as for HDRP (both store current - previous in uv).
* HUD-less frame: as with HDRP, `SupportedRenderingFeatures.active.rendersUIOverlay = false` in `beginContextRendering`
  (URP decides the overlay's owner before that callback) - uGUI Screen Space Overlay is drawn by the engine after URP, the
  plugin copies the back buffer before it.
* Motion blur override, `-fg-diag-off` and the overlay use URP's / PURR's volume components and camera data.
* Opt-in: Project Settings > Graphics > URP > PURR > **Frame Generation (FSR 3.1)** (`PurrRenderFeatures.frameGeneration`,
  off by default). Off: `PurrFrameGenBuildGate` (PURR's editor assembly) keeps the plugin DLLs out of builds -
  `FrameGenPlugin.dll` is preloaded and hooks the swap chain's creation - and the runtime does not start. FrameGen's
  assemblies compile only with `com.unity.ugui` (define FRAMEGEN_UGUI).
* Windows x64 players on Direct3D 12 only; the editor is a no-op. Settings: Project Settings > Frame Generation; presets,
  pacing, Reflex / Anti-Lag 2, F10 menu, F8 overlay and the `-fg-*` command line as documented in
  `Documentation~/FrameGen.md` and the FrameGen repository's README.

Third-party: AMD FidelityFX SDK (MIT) - see `Third Party Notices.md`.
