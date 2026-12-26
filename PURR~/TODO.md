# PURR — backlog

* PURR/Lit: the HDRP Lit features not in it yet (UV sets and planar / triplanar mapping, height map, bent / object-space
  normals, material types, coat, specular occlusion modes, refraction, geometric specular AA); Shader Graph: a PURR
  Lit target (HDRP-style master stack) or URP's Lit target with the same outputs.
* Detail normal in the DepthNormals pass (SSAO's normals): URP's DepthNormals pass is reused without the detail map.
* The HDRP fork's features still to port (U5 in `Milestones.md`): screen probes. Fog: U11 (without volumetrics). Done: sun clipmap, contact shadows, HBAO, cinematic depth of field, reflections (U7),
  anti-flicker (U7; TAA's temporal anti-flicker in U10, PURR TAA).
* PURR Reflections: deferred / Deferred+ (the GBuffer holds normal + smoothness: trace after it, apply in the deferred
  lighting's GI); glossy reflections (the HDRP fork's P4 step 3: stochastic rays + a denoiser - now one mirror ray,
  the history's mips and the albedo mip widen it with roughness); transparent receivers only in PURR/Lit (URP Lit and
  Shader Graphs keep the probes); without inline ray tracing the whole compute shader is unavailable (a screen-trace-only
  variant would serve other GPUs).
* VGeo and a pipeline created again: right after the URP asset changes (Tools > PURR > Project Setup > Lamp Shadows)
  the next Play Mode session drew the sky only (VGeo's geometry missing, blue specks); the session after it was fine.
  Reproduce and find what VGeo keeps from the old pipeline.
* PURR shadow cache (U9): mixed cached shadows (HDRP: static casters cached, dynamic ones drawn over them every frame) -
  a skinned mesh in a lamp's range now keeps the lamp uncached; the renderer scan (every 60 frames) finds a new renderer
  up to a second late; the HDRP fork's PhrrShadowCache has the same late / missed appearance (fixed only in PURR).
* Performance after U12: the café is CPU-bound (~14 ms CPU against ~13 ms GPU at 1080p in the editor) - profile the
  main / render thread (VGeo's culling callbacks, URP's per-camera setup, PURR's per-frame C#). PURR GI at half
  resolution: measure at 1440p / 4K (the HDRP fork: -0.65 ms at 4K). Depth priming is a renderer setting: a PURR
  project setup (Tools > PURR) could set it.
* Brightness calibration against the HDRP fork's café frames - **first re-measure**: the test project's and UNaniteUnity's
  renderers had no post-process resources (made by CreateInstance: `postProcessData` null), so URP ran no
  post-processing at all (no ACES, bloom or grading) in every comparison so far; fixed 2026-09-30. Before that note (same EV100 multiplier, same fitted ACES, the same grading and
  vignette): PURR is +0.4-0.5 EV brighter in sunlight and +0.5-0.9 EV in the shade (with HBAO). Suspects: the sky's
  radiance on PURR GI's rays (URP's default reflection cubemap and its mips against HDRP's sky cubemap), HDRP Lit's
  Disney diffuse against URP's Lambert, HDRP's multi-bounce / specular occlusion from AO. Needs an HDRP reference render
  of the same pose with GI off (the HDRP branch of UNaniteUnity or a copy of the HDRP fork's project).
* The street's shade after PURR Sky (U8) and PURR Fog (U11) is ~0.5 EV darker than the HDRP fork's at the same frame (frame
  510: 27 / 28 / 33 against 37 / 39 / 45; the sunlit street matches): PURR GI gives the shade ~60 % of the HDRP fork's indirect light. Checked
  2026-09-30: GI shaders and volume parameters identical to PHRR's (normalised diff), the sun's E / PI the same, the RT
  scene sees the sky (PurrGI.DebugRender looking up from the street), converged (35 s = 95 s), HBAO -1.4 and PURR
  Reflections -0.5 sRGB only; without PURR GI (URP's unoccluded ambient) the shade is 80 / 88 / 94. Next: the probe
  irradiance at a street point in both forks (needs the HDRP fork's project running), the HDRP frames' GI settings. PURR Fog: transparent objects are not fogged (HDRP fogs them in their
  shader); volumetric fog (HDRP's VBuffer) not ported.
* PURR Sky: the ambient probe is still Unity's (RenderSettings.ambientProbe - baked in a player build like the default
  reflection was); HDRP projects it from its sky cubemap (SH from PURR Sky's capture).
* Bistro in VR (later, a package of its own): the teleport floor is one plane at the street's 0.37 m - the café's floor is
  0.64 m since the interior was lifted.
* PURR TAA (U10): the rack focus and the Vespa still sparkle 3-6 x more than in the HDRP fork (35 / 19 against 6 / 6) - the
  HDRP fork ran TAA before depth of field (and a post-DoF TAA for its physical DoF), URP after it; HDRP's post-sharpen
  (contrast-adaptive) mode; XR (per-eye histories).

## After U13

* PURR Skinning: A/B frames and GPU times against SkinnedMeshRenderer (robot, Anne's 646 blend shapes), motion vectors
  (does URP draw object motion for a still MeshRenderer with precomputed velocity?), PURR GI's ray-traced scene with the
  deformed mesh (RayTracingMode.DynamicGeometry), baked data as an asset (a scene component holds it now), bounds from
  the bones, dual-quaternion option, LODs; later: skinned meshes in VGeo's visibility buffer (a traditional mesh bin,
  instance culling only - no cluster culling).
* Single Pass Instanced XR on PC VR (a user asked): PURR's own passes (TAA, fog, GI half resolution, reflections) and
  VGeo's visibility buffer per eye in a 2-slice array - with the VR package.
* PURR/Skybox Physical: aerial perspective for PURR Fog (its scattering table, U52, is a start); PURR Water: its reflections
  and simulation still run when the surface is in the view's bounds but hidden behind houses or hills; the terrain's layer tiling shows (a stochastic / detail blend).
* PURR GI indoors: fewer rays wasted - importance towards openings / lamps, or a variance-guided hysteresis.

## After U14

* GI in the shade: PURR's is 64 % of the HDRP fork's relative to the sunlit ground, both far darker than the path tracer's
  frames - a controlled test (open box, sky only, white albedo) against an analytic result, the RT scene's albedo (mip 3),
  the Chebyshev weights.
  2026-10-15: the controlled test is UNaniteUnity AgentScripts/GiCalib.cs (uniform sky, ground + wall, albedo 0.5, no
  specular) against a Monte Carlo path tracer of the same geometry (Logs/gicalib_mc.py, multiple bounces): open ground
  0.4953 / 0.500, wall at 1 m 0.3452 / 0.346, ground 1 m before the wall 0.3544 / 0.354 (x sky radiance) - the probes'
  sky, bounce and normalisation are right. The shade gap is elsewhere: the occlusion (URP had no multi-bounce AO - now
  render feature Multi-Bounce AO, HDRP's GTAOMultiBounce; PURR HBAO's Direct Lighting Strength 0.2 also dims the sun where
  HDRP's AO does not), the RT scene's albedo (mip 3 of sRGB base maps), the Bistro's sky cap.
* PURR RT scene, intermittent: after a test replaced its MeshRenderers (destroy + create in one frame), the probes saw only
  the sky (every ray missed) although the acceleration structure had its 2 instances; PurrRtScene.Invalidate() fixed it at
  once. In about every second GiCalib.SetupAt run - find why the rebuild's structure is empty (build recorded into a
  context that is not submitted? a rebuild while the old renderers are pending destruction?).
* The forward pass's GI cost (~1.9 ms at 1080p with GI on) is not in the fetches: occupancy / the VGeo resolve's variant.
* PURR without VGeo: PURR GI's ray tracing scene rebuilt from thousands of MeshRenderers at once hangs the GPU (TDR) -
  build it incrementally (the HDRP fork's RTAS warm-up).
* The sun clipmap's normal offset (debug modes of PurrSunShadows.shader): thin occluders right next to a receiver need
  contact shadows today; a receiver-plane depth bias could replace part of the offset.
* Player build FPS (the editor's UI costs 8-9 ms of CPU per frame). 2026-10-15: UNaniteUnity PurrPlayerBuild +
  PurrPlayerBench (-purrbench <dir>: the Views, frame / CPU / GPU times, screenshots with the HUD). The first Bistro player
  drew no walls or floors (the sky behind them): Graphics settings' BatchRendererGroup Variants stripped DOTS_INSTANCING_ON
  without Entities Graphics - VGeo's build step now keeps them for builds with virtual geometry; and URP's stripping and
  prefiltering removed _MAIN_LIGHT_SHADOWS_SCREEN, which PURR Sun Shadows sets without URP's Screen Space Shadows feature
  (Strict Shader Variant Matching showed it) - kept now. Changed stripping code needs a build without the incremental cache
  (PurrPlayerBuild.BuildClean). Bistro player, 1080p, RTX 3060: 86-105 fps, GPU 9.5-11.6 ms, main thread 1.7 ms.
