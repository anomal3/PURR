# PURR — TODO

Open work found while shipping projects on PURR. Newest first; move an item to CHANGELOG.md when it is done.

## FrameGen: third-party presentation overlays crash the device (VK Play)

- **What happens.** Unity 6000.6.6f1, PURR 17.6.56, RTX 3060 (driver 32.0.16.2147), DirectX 12. A game started from the
  VK Play Game Center gets the overlay `%LOCALAPPDATA%\GameCenter\GCLay64.dll` injected; together with `FrameGenPlugin.dll`
  the D3D12 device is removed within the first frames on every launch (`887a0005`, removed reason `887a002b`,
  `could not create a compute pipeline state object` / `CreateBufferResource ... failed`). The same build started
  directly, or from VK Play with `GCLay64.dll` renamed, runs with generation on (FrameGenPlugin.log: `swapchain INTERCEPTED`,
  FG generating).
- **Why it matters.** The overlay cannot be switched off in VK Play's settings, so a game published there has to ship
  without frame generation (FullUp 2.97: `PurrRenderFeatures.frameGeneration = false`, so `PurrFrameGenBuildGate` leaves
  the DLLs out).
- **To do.**
  - In `UnityPluginLoad`, detect a presentation hook already in the process — `GCLay64.dll`, Steam `gameoverlayrenderer64.dll`,
    Discord `DiscordHook64.dll`, RTSS `RTSSHooks64.dll`, OBS `graphics-hook64.dll` — and leave the swap chain alone; report it
    through `FrameGenStatus.UnavailableReason` (new reason: overlay).
  - Cover overlays injected after the plugin loaded: if creating the FSR proxy swap chain or the first proxy Present fails,
    fall back to Unity's own swap chain instead of losing the device.
  - Optional: a command-line switch / setting that keeps the plugin passive (no IDXGIFactory hook at all) without a rebuild.
  - Test from the VK Play launcher (not only a direct exe start), plus Steam and Discord overlays.

## URP Lit variants: only `USE_LEGACY_LIGHTMAPS` survive stripping (FullUp)

- **What happens.** In FullUp's Windows build (6000.6.6f1) every remaining ForwardLit/GBuffer variant of URP Lit, Simple Lit,
  Baked Lit, TMP SDF-URP Lit and the CTI Shader Graph trees has `USE_LEGACY_LIGHTMAPS` enabled (Lit ForwardLit 8568, GBuffer 2088).
  A project-side stripper that dropped that keyword removed the passes completely and every lit object disappeared
  (High: invisible, Ultra: depth-only blue silhouettes).
- **To do.**
  - Find out what selects the legacy lightmap path in that project (lightmap encoding / lighting settings / URP asset) and
    whether PURR's or URP's stripping should keep only one side of `_ USE_LEGACY_LIGHTMAPS` — about half the lit variants.
  - Note the DOTS paths in `ShaderLibrary/GlobalIllumination.hlsl` and `Shadows.hlsl` (`UNITY_DOTS_INSTANCING_ENABLED && !USE_LEGACY_LIGHTMAPS`)
    when switching: GPU Resident Drawer is on in FullUp.

## D3D12 debug layer error 923 (RTAS scratch buffer)

- Reported on discussions.unity.com for 6000.4.4f1 (`BuildRaytracingAccelerationStructure` scratch buffer not fully inside a
  placed resource, ~9300 instances, Manual RTAS). Unity: fixed in 6.6 a8, no backport to 6.4/6.5.
- **To do.** Confirm on 6000.6.x with `-force-d3d12-debug` on a large ray-traced scene; nothing in PURR works around it, so
  nothing to remove.
