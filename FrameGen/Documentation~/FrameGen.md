# FrameGen: AMD FSR 3.1 Frame Generation in PURR

FrameGen doubles the number of frames on screen by generating intermediate frames with AMD FSR 3.1 (analytical frame
generation; works on NVIDIA, AMD and Intel GPUs with DirectX 12). It is part of PURR (the URP 17 fork,
`com.unity.render-pipelines.universal`) and lives in the package's `FrameGen/` folder
(`Packages/com.unity.render-pipelines.universal/FrameGen`). Included:
- UI protection: uGUI Screen Space - Overlay does not ghost;
- presets for the game's settings menu;
- even frame pacing on monitors without G-SYNC/FreeSync;
- latency reduction through NVIDIA Reflex or AMD Anti-Lag 2.

FrameGen is opt-in and off by default. When it is off, its plugin DLLs are left out of builds and nothing starts.

## Requirements

| What | Requirement |
|---|---|
| Unity | 6000.4 with PURR 17.4.38 or later (FrameGen first shipped in PURR 0.38) |
| Packages | `com.unity.ugui` (any version from 1.0.0). The Input System is optional |
| Platform | Windows 10/11 x64 player, **Direct3D 12** first in Player Settings > Graphics APIs, IL2CPP or Mono |
| Editor | The API is safe to call but does nothing; frame generation runs only in a built Windows x64 player |
| Player's GPU | Any with DirectX 12 and Shader Model 6.2 (FSR 3.1). Reflex: NVIDIA with driver R455+. Anti-Lag 2: Radeon RX 5000+ with Adrenalin 24.7.1+ |
| Camera | A single Base camera rendering to the screen (`Camera.main` or `FrameGenCapture.TargetCamera`); not XR |

The player does not need to install anything: the plugin and FSR DLLs (`FrameGen/Runtime/Plugins/x86_64`) are copied into
the build when frame generation is on, and Reflex and Anti-Lag 2 are part of the GPU drivers.

## 1. Enabling frame generation

FrameGen ships inside PURR, so there is no separate package to install.

1. Make sure the project has `com.unity.ugui` (Package Manager > Unity Registry > uGUI). FrameGen's assemblies
   (`FrameGen.Runtime`, `FrameGen.Editor`) compile only when it is present: both use a `versionDefines` entry that sets
   `FRAMEGEN_UGUI` for `com.unity.ugui` 1.0.0 or later, and a `defineConstraints` entry on that symbol. Without uGUI the
   FrameGen code is not compiled and the DLLs are not built into the player.
2. Open **Edit > Project Settings > Graphics > URP**, category **PURR**, and enable **Frame Generation (FSR 3.1)**
   (`PurrRenderFeatures.frameGeneration`).
3. Open **Edit > Project Settings > Frame Generation (FSR 3.1)** and fix anything the Project Validation section reports
   (see below), in particular **Direct3D 12 first** in the Windows Graphics APIs.

What the toggle controls:
- **Builds:** PURR's editor class `PurrFrameGenBuildGate` sets an include-in-build delegate on the importers of
  `FrameGenPlugin.dll`, `amd_fidelityfx_loader_dx12.dll` and `amd_fidelityfx_framegeneration_dx12.dll`. The DLLs go into a
  build only when the toggle is on and FrameGen's runtime assembly exists. This matters because `FrameGenPlugin.dll` is
  loaded at player start and hooks the creation of the swap chain; players without frame generation keep the plain swap
  chain.
- **Runtime:** with the toggle off, Auto Initialize does nothing. If game code calls `FrameGeneration.Initialize()`
  anyway, the plugin is not in the build, so the status reports `PluginNotLoaded` and nothing is changed.

## 2. Project settings and validation

**Edit > Project Settings > Frame Generation (FSR 3.1)**.

### Settings

The settings are stored in a `FrameGenSettings` asset loaded from `Resources`. Without the asset the defaults apply; the
page has a button that creates it at `Assets/Settings/FrameGen/Resources/FrameGenSettings.asset`.

| Setting | Default | Description |
|---|---|---|
| Auto Initialize | on | Start frame generation after the first scene loads. Disable it to call `FrameGeneration.Initialize()` yourself. |
| Default Preset | Balanced | Preset used until the player chooses one. |
| Default Low Latency | On | NVIDIA Reflex / AMD Anti-Lag 2 until the player chooses. |
| Save Player Choice | on | Store the player's preset and latency choice in PlayerPrefs. |
| Player Prefs Prefix | `FrameGen.` | Prefix of the PlayerPrefs keys. |
| Show Overlay On Start | off | Show the debug overlay at startup. |
| Enable Debug Menu | off | F10 test menu and F8 overlay key, for QA. |
| Debug Ui In Development Builds Only | off | Ignore the overlay and menu in release builds. |
| Command Line | Always | When the `-fg-*` arguments are accepted: Always, DevelopmentBuildsOnly (and the Editor) or Never. |

### Project Validation

| Check | Severity | Fix button |
|---|---|---|
| The active render pipeline asset is URP (PURR) | Error | — |
| PURR > Frame Generation (FSR 3.1) is enabled | Error | Enable |
| Player Settings > Allow HDR Display Output is on (the UI is then interpolated, see [UI](#7-ui)) | Warning | — |
| Windows: Direct3D 12 is first in Graphics APIs (automatic API selection counts as an error, the game may start on D3D11) | Error | Move D3D12 to the top |
| The three plugin DLLs exist and import as "Windows x64 only, no Editor" (in the Editor the DLL would hook the swap chains of the Editor's windows) | Error | Fix |
| The active build target is not Windows x64 | Info | — |
| No settings asset (defaults apply) | Info | — |

Before every Windows x64 build the errors are logged to the console as warnings. The build is not stopped.

You do not need to enable anything in the URP asset or renderer for depth and motion vectors: FrameGen's render pass
requests both itself.

## 3. How it works in URP

After the first scene loads (Auto Initialize), FrameGen creates a `FrameGen` object (`DontDestroyOnLoad`) that intercepts
Unity's swap chain, gathers the FSR inputs from URP and enables the default preset and latency reduction. Nothing of its
own appears on screen.

Every frame:
1. `RenderPipelineManager.beginContextRendering`: when UI protection is active, FrameGen sets
   `SupportedRenderingFeatures.active.rendersUIOverlay = false` (URP chooses the overlay's owner just before this
   callback). uGUI Screen Space - Overlay is then drawn by the engine after URP, not inside URP's render graph.
2. `RenderPipelineManager.beginCameraRendering` of the main camera (a Base camera rendering to the screen):
   `FrameGenInputsPass`, a URP `ScriptableRenderPass` at `BeforeRenderingPostProcessing`, is enqueued in the camera's
   renderer. It requests depth and motion vectors (`ConfigureInput`) and, in a render graph pass, a compute shader
   (`Runtime/Resources/FrameGenCopyInputs.compute`) copies `_CameraDepthTexture` and URP's motion vectors into persistent
   R32F / RG16F textures at render resolution (URP Render Scale), with the rows flipped. The textures keep the same
   `ID3D12Resource` between frames and are recreated when the render resolution changes.
3. The same pass reads this frame's TAA jitter from the camera: the jittered projection
   (`UniversalCameraData.GetProjectionMatrix()`) against `Camera.projectionMatrix`, which has no jitter. Without TAA the
   jitter is zero.
4. `RenderPipelineManager.endContextRendering`: the back buffer holds the finished frame without UI. The plugin copies it
   as the HUD-less image and prepares FSR on the render thread.
5. The engine draws uGUI and presents; the FSR proxy swap chain generates the intermediate frame and finds the UI from the
   difference between the back buffer and the HUD-less copy.

Conventions passed to FSR (for anyone changing the pass): URP stores motion vectors as current - previous in UV, and
the copy flips the rows, so the motion vector scale is (-width, +height). URP translates clip space by the jitter (the
image moves by +jitter), so the jitter is passed as (+x, -y).

To check that it runs: start the build with `-fg-overlay`, and an `N fps on screen (game M)` overlay appears in the corner.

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

A ready-made example is the `FrameGenSettingsPanel` component in `FrameGen/Samples~/SettingsMenu`. It is not listed
in the Package Manager's Samples tab: copy the folder into your project's `Assets`. Add the component to a GameObject in
the scene and it builds the panel itself, or bind it to your own Dropdown/Toggle controls.

**Tip:** `LatencyTech` becomes known after the swap chain is created (the game's first frame). If the menu is built
earlier, refresh the latency list on `Changed` or when the menu opens.

## 5. Game events

| Situation | Call |
|---|---|
| Teleport, camera switch, cutscene, level load without a scene change | `FrameGeneration.ResetHistory()`, otherwise there is one smeared frame (scene changes and render resolution changes are handled automatically) |
| Temporarily disable generation (cutscene, video) | `FrameGeneration.SetPreset(FrameGenPreset.Off, save: false)`, afterwards `SetPreset(player's choice, save: false)` |
| The game stores settings itself | Project Settings > Save Player Choice = off; at startup call `SetPreset(..., save: false)` and `SetLowLatency(..., save: false)` |
| Multiple cameras | `FrameGenCapture.TargetCamera = mainCamera;` (a Base camera rendering to the screen) |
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
  stays on screen for the same time. A cap that would take more than 15% of the game's own frames is not applied (89 fps on
  a 180 Hz monitor stays 89, not 45): artefacts and latency depend on the real frame rate. On a G-SYNC/FreeSync monitor the
  cap can be disabled (`FrameGenProfile.baseRateCap = None`).
- **Motion blur ×0.5:** recommended for x2; for a fast camera `Off` is better (`FrameGenProfile.motionBlur`). FrameGen
  scales the URP **Motion Blur** volume override's intensity with a global Volume of priority 10000 (weight 0.5 for Half,
  1 for Off) while generation is active; other motion blur parameters are left as they are.

## 7. UI

Only UI drawn **after** the frame avoids ghosting: uGUI **Screen Space - Overlay** (which most games use).
- **Screen Space - Camera and World Space** are part of the scene: FSR interpolates them, so ghosting is possible during motion.
- **HDR output** (Player Settings > Allow HDR Display Output, active on an HDR display): URP draws the UI into a separate
  buffer and composites it in its final pass, so the UI cannot be handed to the engine. UI protection is disabled
  automatically; frame generation still works, but the UI is interpolated.

## 8. Debugging

| What | How |
|---|---|
| Overlay: game and display fps, FSR state, latency, pacing | `FrameGenDebugUI.OverlayVisible = true` or `-fg-overlay` |
| Test menu (F10 for presets and FSR debugging, F8 for the overlay) | `FrameGenDebugUI.MenuEnabled = true` or `-fg-menu`; works with the Input System or the legacy Input Manager |
| Development Builds only | Project Settings > Debug Ui In Development Builds Only |
| Plugin log | `<Game>_Data/Plugins/x86_64/FrameGenPlugin.log` |
| Render pass | Frame Debugger / profiler: "FrameGen inputs (depth + motion vectors)" |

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
- **A/B measurement** (results in Player.log; the first seconds after each switch are discarded):
  - `-fg-abtest <sec>`: Off against the preset (`-fg-preset`);
  - `-fg-abtest <sec> -fg-abmode latency`: latency reduction Off against On;
  - `-fg-abtest <sec> -fg-abmode pacing`: uncapped base rate against even pacing.
- **Diagnostics:**
  - `-fg-pan <deg/s>`: deterministic yaw of the main camera, identical in every run;
  - `-fg-pitch <deg/s>`: the camera slowly looks up (checks the sign of the vertical motion vector component);
  - `-fg-orbit <deg/s>`: orbit around the object tagged Player (checks per-object motion vectors);
  - `-fg-teleport x,y,z`: place the object tagged Player at a point on start;
  - `-fg-diag-fps N`: cap the game at N frames per second;
  - `-fg-diag-off blur,fog,ssr,ao,taa`: disable URP / PURR effects to find the source of artefacts: `blur` URP Motion
    Blur, `fog` PURR Fog volumetric fog, `ssr` PURR Reflections, `ao` PURR HBAO (through a global Volume of priority
    20000), `taa` the camera's anti-aliasing (set to None);
  - `-fg-diag`: once a second reads back the depth and motion vector copies that go to FSR and writes to Player.log how
    many pixels move, the median shift in render pixels and the shift expected from the camera rotation.

## 9. Limitations and risks

- **Only works in a Windows x64 player on DirectX 12.** There is no generation on D3D11/Vulkan or in the Editor: the API
  reports the reason (`FrameGenStatus.UnavailableReason`).
- **Swap chain interception.** Unity does not let you substitute your own swap chain, so the plugin intercepts its
  creation (`UnityPluginLoad`, an `IDXGIFactory` hook). Tested on Unity 6000.4.4f1. After a Unity upgrade, check the
  overlay: it should show `swapchain INTERCEPTED`, `Unity==wrapper YES`.
- **Third-party overlays** (Steam, Discord, RTSS, OBS) also intercept presentation; test with them.
  **Known issue (Unity 6000.6.6f1, RTX 3060, driver 32.0.16.2147):** the VK Play Game Center overlay
  (`%LOCALAPPDATA%\GameCenter\GCLay64.dll`, injected when the game is started from VK Play) together with `FrameGenPlugin.dll`
  makes the D3D12 device removed within the first frames (`887a0005`, reason `887a002b`), every launch; the same build
  started directly, or from VK Play with `GCLay64.dll` renamed, runs with generation on. The overlay cannot be switched off
  in VK Play's settings, so a project published there has to ship without frame generation for now (FullUp 2.97 does).
  TODO: detect a foreign presentation hook already in the process (GCLay64, Steam `gameoverlayrenderer64`, Discord,
  RTSS) in `UnityPluginLoad` and leave the swap chain alone (status `UnavailableReason` = overlay), or fall back without
  a crash if the proxy swap chain cannot be created.
- **Anti-cheat:** DXGI interception looks similar to what overlays and cheats do. For online games with EAC/BattlEye,
  clear it with the anti-cheat vendor.
- **A single camera** rendering to the screen: one Base camera, no render texture target. Split-screen, multiple windows
  and XR are not supported (the input pass skips XR cameras).
- **HDR displays:** passing HDR to FSR is implemented but has not been tested on an HDR monitor; with HDR output the UI is
  interpolated (see [UI](#7-ui)).
- **AMD Anti-Lag 2:** only the call sequence has been verified (without an AMD GPU). Check the latency
  on a Radeon: driver overlay Alt+Shift+L.
- **Reflex with FSR FG** barely reduces latency: the FSR proxy keeps the frame queue short by itself. Without generation Reflex
  cuts latency roughly in half.

## 10. Licences and names

Third-party components: `FrameGen/Third Party Notices.md` (AMD FSR, NVIDIA NVAPI, AMD Anti-Lag 2, all MIT). Keep these
notices in the game's licences section. Menu names follow the rights holders' guidelines:
- "AMD FSR 3 Frame Generation": [AMD FidelityFX naming guidelines](https://gpuopen.com/fidelityfx-naming-guidelines/);
- "NVIDIA Reflex Low Latency": NVIDIA's guidelines.
