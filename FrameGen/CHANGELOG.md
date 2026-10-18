# Changelog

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
