# PURR — backlog

* PURR/Lit: the HDRP Lit features not in it yet (UV sets and planar / triplanar mapping, height map, bent / object-space
  normals, material types, coat, specular occlusion modes, refraction, geometric specular AA); Shader Graph: a PURR
  Lit target (HDRP-style master stack) or URP's Lit target with the same outputs.
* Detail normal in the DepthNormals pass (SSAO's normals): URP's DepthNormals pass is reused without the detail map.
* The HDRP fork's features still to port (U5 in `Milestones.md`): screen probes, fog (the street's haze: URP has no
  volumetric / height fog). Done: sun clipmap, contact shadows, HBAO, cinematic depth of field, reflections (U7),
  anti-flicker (U7; the HDRP fork's temporal anti-flicker - TAA's history strength - has no URP counterpart yet).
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
* PURR GI's lookup runs per pixel at full resolution (the HDRP fork resolves at half resolution): measure, then decide.
* Brightness calibration against the HDRP fork's café frames - **first re-measure**: the test project's and UNaniteUnity's
  renderers had no post-process resources (made by CreateInstance: `postProcessData` null), so URP ran no
  post-processing at all (no ACES, bloom or grading) in every comparison so far; fixed 2026-09-30. Before that note (same EV100 multiplier, same fitted ACES, the same grading and
  vignette): PURR is +0.4-0.5 EV brighter in sunlight and +0.5-0.9 EV in the shade (with HBAO). Suspects: the sky's
  radiance on PURR GI's rays (URP's default reflection cubemap and its mips against HDRP's sky cubemap), HDRP Lit's
  Disney diffuse against URP's Lambert, HDRP's multi-bounce / specular occlusion from AO. Needs an HDRP reference render
  of the same pose with GI off (the HDRP branch of UNaniteUnity or a copy of the HDRP fork's project).
* The street's shade after PURR Sky (U8) is still ~0.8 EV darker than the HDRP fork's at the same frame (frame 510: 18 /
  19 / 23 against 37 / 39 / 45; the path tracer brighter still): suspects - the HDRP fork's haze (fog in-scatter, PURR has
  no fog), PURR GI against PHRR GI on the same scene (probe irradiance at a street point, both forks), the exposure gap.
* PURR Sky: the ambient probe is still Unity's (RenderSettings.ambientProbe - baked in a player build like the default
  reflection was); HDRP projects it from its sky cubemap (SH from PURR Sky's capture).
* Bistro in VR (later, a package of its own): the teleport floor is one plane at the street's 0.37 m - the café's floor is
  0.64 m since the interior was lifted.
* Antialiasing (the user asked 2026-09-30, planned after the lamps' shadow cache): (1) STP (Unity 6's spatial-temporal
  post-processing) at 100 % render scale - temporal AA without upscaling, as an option next to URP's TAA; (2) the HDRP
  fork's TAA controls (history sharpening, anti-flicker = history strength, speed rejection) on URP's TAA. Both as
  settings (PURR render features / the camera).
