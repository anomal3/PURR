# Changelog

## [PURR 17.4.38] — 2026-10-18
Merged into PURR (the URP 17 fork, `com.unity.render-pipelines.universal`) as the folder `FrameGen/`; the HDRP side is
replaced by URP's. The native plugin and the public API are unchanged.
- `FrameGenInputsPass`: a URP render pass enqueued into the main camera's renderer from `beginCameraRendering`
  (BeforeRenderingPostProcessing); a compute shader copies URP's depth and motion vectors for FSR. TAA jitter comes from
  the camera's matrices and is passed as (+x, -y).
- HUD-less frame: `rendersUIOverlay` is turned off in `beginContextRendering`, as with HDRP.
- Motion blur override and `-fg-diag-off` use URP's / PURR's volume components (`-fg-diag-off` options: blur, fog, ssr,
  ao, taa).
- Opt-in: Project Settings > Graphics > URP > PURR > Frame Generation (FSR 3.1), off by default. Off: the plugin DLLs are
  left out of builds (`PurrFrameGenBuildGate`) and nothing starts.
- The assemblies compile only with `com.unity.ugui` (`FRAMEGEN_UGUI`).
- Project validation checks URP (PURR), the PURR toggle and Allow HDR Display Output instead of HDRP and its motion
  vectors.
- The Settings Menu sample is not registered in the Package Manager; copy `Samples~/SettingsMenu` into the project.
- Documentation `Documentation~/FrameGen.md` updated for PURR.

## [0.8.0] — 2026-09-24
Package for handing over to developers.
- The debug overlay and test menu no longer appear on their own: use `FrameGenDebugUI.OverlayVisible` /
  `FrameGenDebugUI.MenuEnabled`, the project settings, or the `-fg-overlay` / `-fg-menu` arguments.
- Project Settings > Frame Generation (FSR 3.1): auto start, default preset and latency reduction, saving the player's
  choice, debug UI, allowing command-line arguments; project validation with fix buttons.
- Pre-build check for Windows x64 (HDRP, motion vectors, D3D12 first, DLLs and their import settings).
- API for game menus: `FrameGeneration.GetStatus()` (`FrameGenStatus`: availability and reason, game and display fps,
  latency, pacing), `FrameGenOptions` (lists and item labels), `FrameGeneration.SetLowLatency`, `Initialize`.
- The Input System is no longer required (the test menu also works with the legacy Input Manager).
- `Samples~/SettingsMenu` sample: a uGUI settings panel.
- Documentation `Documentation~/FrameGen.md`, `Third Party Notices.md`.
- Internal classes (`FrameGenNative`, overlay, menu, diagnostics) are hidden from game code.
- Removed `FrameGenBootstrap.AutoCreate / ShowOverlay / CreateMenu` and `FrameGeneration.DefaultPreset /
  DefaultLowLatency`; replaced by the project settings.

## [0.7.0] — 2026-09-23
- AMD Anti-Lag 2; a single `LowLatency` setting for Reflex and Anti-Lag 2 (DLL API v4).

## [0.6.0] — 2026-09-23
- NVIDIA Reflex (Sleep, markers, latency report, limiter), even frame pacing, motion blur under FG.

## [0.5.0] — 2026-09-23
- First version: HDRP inputs, HUD-less, presets, F10 menu, F8 overlay, A/B measurement.
