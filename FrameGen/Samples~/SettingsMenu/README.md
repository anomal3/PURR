# Settings Menu (sample)

`FrameGenSettingsPanel` is a uGUI frame generation settings panel:
- preset (Off / Quality / Balanced / Performance) with a description;
- latency reduction: the label and options depend on the GPU (NVIDIA Reflex / AMD Anti-Lag 2);
- debug overlay toggle;
- status line: whether FSR is generating, game and display fps, latency.

**Getting it.** The sample is in PURR's `FrameGen/Samples~/SettingsMenu` folder and is not listed in the Package
Manager's Samples tab: copy the folder into your project's `Assets`. It needs `com.unity.ugui` and frame generation
enabled in Project Settings > Graphics > URP > PURR > Frame Generation (FSR 3.1).

**Quick look.** Create an empty GameObject in the first scene and add `FrameGenSettingsPanel`. The panel appears
in the top-right corner of the built game. In the Editor it shows "Available in the built game only.".

**In your own menu.** Assign your own Dropdown / Text / Toggle in the Inspector and the component fills and wires them. Or
move the calls you need into your menu code: the panel only uses the package's public API, and everything is described
in the comment at the top of the file.

The labels are in English; use the value names of `FrameGenPreset` and `FrameGenLowLatency` as localisation keys.
