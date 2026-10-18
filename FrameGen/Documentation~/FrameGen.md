# FrameGen: AMD FSR 3.1 Frame Generation for Unity HDRP

The package doubles the number of frames on screen by generating intermediate frames with AMD FSR 3.1 (analytical FG, works
on NVIDIA, AMD and Intel GPUs with DirectX 12). Included:
- UI protection: the interface does not ghost;
- presets for the settings menu;
- even frame pacing on monitors without G-SYNC/FreeSync;
- latency reduction through NVIDIA Reflex or AMD Anti-Lag 2.

## Requirements

| What | Requirement |
|---|---|
| Unity | 6000.4, HDRP 17.4 |
| Platform | Windows 10/11 x64, **Direct3D 12**, built game (IL2CPP or Mono) |
| Editor | The API is safe to call, but generation does not run; test in a built game |
| Player's GPU | any with DX12 and Shader Model 6.2 (FSR 3.1); Reflex: NVIDIA with driver R455+; Anti-Lag 2: Radeon RX 5000+ with Adrenalin 24.7.1+ |
| Camera | a single main camera rendering to the screen (`Camera.main` or `FrameGenCapture.TargetCamera`) |

The player does not need to install anything: the plugin and FSR DLLs are part of the package and are copied into the build automatically,
and Reflex and Anti-Lag 2 are part of the GPU drivers.

## 1. Installation

Package Manager > **+** > **Add package from tarball…** > `com.framegen.fsr3-<version>.tgz`.
Or, if the package is a folder: **Add package from disk…** > `package.json`.

Dependencies (installed automatically): HDRP 17.4, uGUI 2.0. The Input System is optional.

Unity 6 logs "Package 'com.framegen.fsr3' has been installed without a signature" to the console: this is how Unity marks
any package that does not come from the Unity registry. It does not affect anything.

## 2. Project validation

**Edit > Project Settings > Frame Generation (FSR 3.1)** > "Project Validation" section. Required:
- HDRP is the active render pipeline;
- motion vectors are enabled in the HDRP assets of all quality levels;
- **Direct3D 12 first** in Player Settings > Windows > Graphics APIs (the "Move D3D12 to the top" button);
- the plugin DLLs are present, with import set to "Windows x64 only".

The same checks are logged to the console as warnings before every Windows x64 build.

## 3. Works out of the box

After installation you do not have to call anything. In a built game, after the first scene loads, the package:
- intercepts Unity's swapchain;
- gathers HDRP depth and motion vectors;
- enables the **Balanced** preset and latency reduction.

Nothing of its own appears on screen.

To check: run the build with `-fg-overlay`, and an `N fps on screen (game M)` overlay appears in the corner.

## 4. Game settings menu

```csharp
using FrameGen;

// "Frame Generation" item: Off / Quality / Balanced / Performance
foreach (FrameGenPreset p in FrameGenOptions.Presets)
    dropdown.options.Add(new Dropdown.OptionData(FrameGenOptions.PresetName(p)));   // labels go through your localisation
dropdown.value = System.Array.IndexOf(FrameGenOptions.Presets, FrameGeneration.Preset);
dropdown.onValueChanged.AddListener(i => FrameGeneration.SetPreset(FrameGenOptions.Presets[i]));  // saved automatically

// "Latency reduction" item: the label and options depend on the GPU
FrameGenLatencyTech tech = FrameGeneration.LatencyTech;           // Reflex / AntiLag2 / None
label.text = FrameGenOptions.LowLatencyFeatureName(tech);         // "NVIDIA Reflex Low Latency" / "AMD Radeon Anti-Lag 2"
FrameGenLowLatency[] modes = FrameGenOptions.LowLatencyModes(tech);   // only Reflex has Boost
latencyDropdown.onValueChanged.AddListener(i => FrameGeneration.SetLowLatency(modes[i]));

// Unavailable (Editor, not DX12, ...): greyed-out item with a hint
FrameGenStatus status = FrameGeneration.GetStatus();
dropdown.interactable = status.Available;
hint.text = FrameGenOptions.UnavailableText(status.UnavailableReason);

// Refresh the UI on any change (including from the debug menu)
FrameGeneration.Changed += RefreshMenu;
```

A ready-made example is **Samples > Settings Menu** in the Package Manager: the `FrameGenSettingsPanel` component. You can
add it to a GameObject in the scene and it builds the panel itself, or bind it to your own Dropdown/Toggle controls.

**Tip:** `LatencyTech` becomes known after the swapchain is created (the game's first frame). If the menu is built
earlier, refresh the latency list on `Changed` or when the menu opens.

## 5. Game events

| Situation | Call |
|---|---|
| Teleport, camera switch, cutscene, level load without a scene change | `FrameGeneration.ResetHistory()`, otherwise there is one smeared frame (scene changes are handled automatically) |
| Temporarily disable generation (cutscene, video) | `FrameGeneration.SetPreset(FrameGenPreset.Off, save: false)`, afterwards `SetPreset(player's choice, save: false)` |
| The game stores settings itself | Project Settings > Save Player Choice = off; at startup call `SetPreset(..., save: false)` and `SetLowLatency(..., save: false)` |
| Multiple cameras | `FrameGenCapture.TargetCamera = mainCamera;` |
| Starting outside the first scene (for example after a launcher screen) | Project Settings > Auto Initialize = off; call `FrameGeneration.Initialize()` when needed |

## 6. Presets

| Preset | Generation | Min. base (with FG) | Even pacing | Motion blur under FG |
|---|---|---|---|---|
| Off | — | — | — | as in the scene |
| Quality | on, no async compute | 60 | yes | ×0.5 |
| Balanced (default) | on, async compute | 45 | yes | ×0.5 |
| Performance | on, async compute | 30 | no (maximum frames; even only with VRR) | ×0.5 |
| Custom | `FrameGeneration.SetCustomProfile(profile)` | | | |

- **Min. base:** if the game cannot sustain the minimum with FG, generation pauses automatically (`FrameGenStatus.AutoDisabled`)
  and resumes when there is headroom again.
- **Even pacing:** the base rate is capped to a fraction of the monitor refresh rate (at 180 Hz: 45 -> 90 on screen) so that every frame
  stays on screen for the same time. On a G-SYNC/FreeSync monitor it can be disabled (`FrameGenProfile.baseRateCap = None`).
- **Motion blur ×0.5:** recommended for x2; for a fast camera `Off` is better (`FrameGenProfile.motionBlur`).

## 7. UI

Only UI drawn **after** the frame avoids ghosting: uGUI **Screen Space - Overlay** (which most games use).
- **Screen Space - Camera and World Space** are part of the scene: FSR interpolates them, so ghosting is possible during motion.
- **HDR output** (HDRP HDR Output): HDRP blends the UI into the frame itself, so UI protection is disabled automatically.

## 8. Debugging

| What | How |
|---|---|
| Overlay: game and display fps, FSR state, latency, pacing | `FrameGenDebugUI.OverlayVisible = true` or `-fg-overlay` |
| Test menu (F10 for presets and FSR debugging, F8 for the overlay) | `FrameGenDebugUI.MenuEnabled = true` or `-fg-menu` |
| Development Builds only | Project Settings > Debug UI In Development Builds Only |
| Plugin log | `<Game>_Data/Plugins/x86_64/FrameGenPlugin.log` |

Command-line arguments (Project Settings > Command Line: Always / DevelopmentBuildsOnly / Never):
- **Mode selection:**
  - `-fg-preset Off|Quality|Balanced|Performance`
  - `-fg-latency off|on|boost`
  - `-fg-pacing none|half|even`
  - `-fg-blur keep|half|off`
  - `-fg-min <fps>`
  - `-fg-ui on|off`
  - `-fg-async on|off`
- **FSR debugging:**
  - `-fg-debug TearLines,DebugView,OnlyGenerated`
- **A/B measurement:**
  - `-fg-abtest <sec> [-fg-abmode latency|pacing]`, writes to Player.log
- **Diagnostics:**
  - `-fg-orbit` / `-fg-pan <deg/s>`
  - `-fg-teleport x,y,z`
  - `-fg-diag-fps N`
  - `-fg-diag-off blur,fog,ssr,ao,dlss,taa`
  - `-fg-diag`

## 9. Limitations and risks

- **Only works in a Windows x64 build on DirectX 12.** There is no generation on D3D11/Vulkan or in the Editor: the API reports
  the reason (`FrameGenStatus.UnavailableReason`).
- **Swapchain interception.** Unity does not let you substitute your own swapchain, so the plugin intercepts its creation
  (`UnityPluginLoad`, an `IDXGIFactory` hook). Tested on Unity 6000.4.4f1. After a Unity upgrade, check the overlay:
  it should show `swapchain INTERCEPTED`, `Unity==wrapper YES`.
- **Third-party overlays** (Steam, Discord, RTSS, OBS) also intercept presentation; test with them.
- **Anti-cheat:** DXGI interception looks similar to what overlays and cheats do. For online games with EAC/BattlEye, clear it with the anti-cheat vendor.
- **A single camera** rendering to the screen. Split-screen and multiple windows are not supported.
- **HDR monitors:** passing HDR to FSR is implemented but has not been tested on an HDR monitor.
- **AMD Anti-Lag 2:** only the call sequence has been verified (without an AMD GPU). Check the latency
  on a Radeon: driver overlay Alt+Shift+L.
- **Reflex with FSR FG** barely reduces latency: the FSR proxy keeps the frame queue short by itself. Without generation Reflex
  cuts latency roughly in half.

## 10. Licences and names

Third-party components: `Third Party Notices.md` in the package (AMD FSR, NVIDIA NVAPI, AMD Anti-Lag 2, all MIT). Keep these
notices in the game's licences section. Menu names follow the rights holders' guidelines:
- "AMD FSR 3 Frame Generation": [AMD FidelityFX naming guidelines](https://gpuopen.com/fidelityfx-naming-guidelines/);
- "NVIDIA Reflex Low Latency": NVIDIA's guidelines.
