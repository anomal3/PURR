# PURR — milestones

**PURR - Proper Universal-Resolution Render**: a fork of the Universal Render Pipeline 17.4.0, the successor of PHRR
(*Proper High-Resolution Render*, the HDRP 17.4.0 fork with VGeo inside, `anomal3/PHRR`). Unity develops URP and no
longer adds features to HDRP, so PHRR is now the source features are ported from, and this package is where they live
from now on, together with what URP lacks. (Named PURR on 2026-09-30; its first commits called it "PHRR on URP".) It
keeps the URP package id `com.unity.render-pipelines.universal`, so URP content (pipeline and renderer assets,
renderer features, Shader Graph's URP target, VFX Graph, URP materials) keeps working unchanged.

**Base**: URP 17.4.0 as published in the Unity registry (Documentation~ and Samples~ left out) - the first commit,
also on the branch `urp-upstream`. A newer URP goes onto `urp-upstream` as a new vendor commit and the PURR commits are
rebased onto it. PURR's changes stay small edits in URP's files (marked `// PURR:`) plus PURR's own files in `PURR`
folders (`Shaders/PURR`, `Editor/PURR`, `Runtime/PURR`), so the rebases stay easy.

**Licensing**: URP's code and our changes to it stay under the Unity Companion License (`LICENSE.md`). VGeo, when it
moves in (folder `VGeo`), keeps its own license (`VGeo/NOTICE.md`: GPL-3.0 with a Unity exception as in the HDRP fork,
MIT No Attribution since 17.6.58),
never mixed with URP's code in one file.

**Rules** (as in the HDRP fork): plan and risks here before coding; measure (Play Mode, 1080p / 1440p / 4K, GPU pass
profile); image tests against the HDRP fork and against a path-traced reference where it applies; local commits by
Roman without co-authors; no code from Unreal Engine (public talks and papers only).

**Test project**: `D:/UnityGithub/PURRTest` (Unity 6000.4.4f1, `Packages/manifest.json` ->
`"com.unity.render-pipelines.universal": "file:../../PURR"`), `Assets/Editor/PurrSetup.cs` (batch mode:
URP asset, PURR/Lit test scene, shader report, render to PNG).

## U0 — fork and baseline

1. This repository: URP 17.4.0 vendor commit, the package's display name and description, this plan. (done)
2. The test project renders with the fork (Forward+ and Deferred+), no errors. (done: see the log below)

## U1 — PURR/Lit, the HDRP-style main shader

The user's main requirement: next to URP's own shaders, a second main lit shader like HDRP's Lit - Base Map, Normal
Map, Mask Map - so HDRP content comes over as it is.

* `Shaders/PURR/PurrLit.shader`, `PurrLitInput.hlsl`, `PurrLitPasses.hlsl`: HDRP Lit's material on URP Lit's passes
  (UniversalForward incl. Forward+, UniversalGBuffer for Deferred / Deferred+, ShadowCaster, DepthOnly, DepthNormals,
  Meta, MotionVectors, XRMotionVectors). URP's pass files are reused (their names `_BaseMap`, `_BumpMap`, `_Cutoff`,
  `_Surface`, ... are `#define`d to HDRP's), SRP Batcher and DOTS instancing compatible.
* Properties with HDRP's names: `_BaseColorMap` / `_BaseColor`; `_MaskMap` (R metallic, G ambient occlusion, B detail
  mask, A smoothness) with `_MetallicRemapMin/Max`, `_SmoothnessRemapMin/Max`, `_AORemapMin/Max`, or `_Metallic` /
  `_Smoothness` without it; `_NormalMap` / `_NormalScale`; `_DetailMap` (HDRP layout: R albedo, G normal Y, B
  smoothness, A normal X; overlays as HDRP) with `_DetailAlbedoScale`, `_DetailNormalScale`, `_DetailSmoothnessScale`,
  `_LinkDetailsWithBase`; `_EmissiveColor` (HDR, HDRP's final value) x `_EmissiveColorMap`, `_AlbedoAffectEmissive`,
  `_EmissiveExposureWeight`; `_SurfaceType`, `_BlendMode`, `_AlphaCutoffEnable` / `_AlphaCutoff`,
  `_DoubleSidedEnable` / `_DoubleSidedNormalMode` (HDRP's flip / mirror / none on back faces).
* Keywords with HDRP's names (`_NORMALMAP`, `_MASKMAP`, `_DETAIL_MAP`, `_EMISSIVE_COLOR_MAP`, `_ALPHATEST_ON`,
  `_DOUBLESIDED_ON`, `_SURFACE_TYPE_TRANSPARENT`), derived from the properties by `PurrLitShaderGUI.SetupMaterial`.
* `Editor/PURR/PurrLitShaderGUI.cs`: HDRP-like inspector (Surface Options, Surface Inputs, Detail Inputs, Emission
  Inputs, Advanced Options). `Editor/PURR/PurrMaterialConverter.cs`: Tools > PURR > Convert Materials to PURR Lit -
  HDRP Lit materials (also with HDRP missing from the project: the material file still names HDRP Lit's shader and
  keeps its properties) switch over as they are, URP Lit materials get their properties renamed.
* Not in PURR/Lit yet (HDRP Lit has them): UV1-3 / planar / triplanar mapping, height map (parallax, tessellation),
  bent normals, object-space normals, material types (subsurface scattering, translucency, anisotropy, iridescence,
  specular color), coat mask, specular occlusion modes, refraction, geometric specular AA.

## U2 — physical light units and exposure (next)

HDRP content is lit in physical units (the sun 100 000 lux, lamps in lumens / candela, emission in nits) and seen
through a camera exposure (EV100, fixed or automatic). URP has no exposure: its lights are in "display" units. PURR
brings HDRP's model over:

* a `PURR Exposure` volume component (Fixed EV100, Automatic histogram with limits, compensation, adaptation speeds,
  metering mask) - HDRP's exposure compute shaders copied (`Runtime/PURR/Exposure`).
* pre-exposure as HDRP does it: the camera's exposure multiplier scales the lights' colors when URP uploads them
  (main light, additional lights incl. Forward+ and Deferred+ light buffers), the ambient probe / APV / lightmaps and
  reflection probes in the GI functions (`ShaderLibrary/GlobalIllumination.hlsl`), the sky shader; emission by
  `_EmissiveExposureWeight` (already in PURR/Lit: `_PurrExposureParams`). Unlit / UI / particles stay at display
  brightness as in URP.
* automatic exposure reads back 1-2 frames late for the CPU side (the lights) - the adaptation is slow, as HDRP's.
* risk: URP's color buffer is B10G11R11 by default: the sun on a smooth surface (100 000 lux x a sharp GGX lobe) must
  never be written unexposed - hence pre-exposure, never post-exposure.

## U3 — the Bistro on PURR

The café scene of the HDRP fork (UNaniteUnity `Assets/UNaniteTest/Bistro`) in the test project: its HDRP Lit
materials through the converter, the lights with their physical intensities (U2), a PURR sky (HDRI in nits), the same
camera path - side by side with the HDRP fork's café video.

## U4 — VGeo in PURR

VGeo already renders under URP (the frozen UNanite repository's 0.15.0: RenderGraph passes next to URP's). It moves
into this package (folder `VGeo`, as in the HDRP fork) with the HDRP fork's later work merged, then the native hooks:
VGeo's visibility buffer resolved into URP's GBuffer (Deferred+) and its depth into URP's depth, VGeo's sun clipmap as
URP's main light shadow, VGeo's GI proxies for the ray-traced GI (U5).

## U5 — PHRR's lighting features on PURR

In the order of their weight in the HDRP fork's look, each against the path-traced reference where it applies:
sun clipmap shadows (cached pages, disk filter), PURR GI (world probes, inline ray tracing, lamps in GI; screen probes),
HBAO / contact shadows, PHRR's depth of field, volumetric fog and haze, screen-space reflections / glass, PHRR's
anti-flicker (probe hysteresis, TAA settings). HDRP features URP already has keep URP's version (SSAO, decals, bloom,
tonemapping, APV, motion blur) unless the HDRP fork's look needs more.

## U5a — shadows first (2026-09-30, the user's priority)

Side by side with the HDRP fork (the Bistro's tracked camera frames, same EV) PURR's shadows fell short three ways:
(1) the sun's shadow map - URP's four cascades (150 m, 4096, hard PCF) lost the chairs' and plants' fine shadows and
drew one hard edge everywhere, where the HDRP fork has VGeo's sun clipmap (about a texel per pixel, a disk filter,
contact-hardening penumbrae); (2) small-scale contact - no contact shadows (the HDRP fork's 0.3 m ray march) at the
bollards' feet and chair legs; (3) ambient occlusion - URP's SSAO against PHRR HBAO (1.25, 1 m, temporal): the shaded
café front and the plants stayed brighter.

1. **PURR Sun Shadows** (done): the main light's shadow resolved per pixel into URP's screen-space shadow texture
   (`Hidden/PURR/SunShadows`, keyword `_MAIN_LIGHT_SHADOWS_SCREEN`: the path URP's forward, Forward+, deferred and
   Deferred+ lighting already read; transparents keep URP's cascades) = the provider's shadow with URP's cascades (its
   alone where it has a page, or the darker of both) x PURR Contact Shadows. Enqueued with the renderer features'
   passes (`PurrPasses`), after the prepass in forward, after the GBuffer in deferred: URP schedules the depth prepass
   (ConfigureInput). The provider's normal offset takes the geometry's normal rebuilt from the depth buffer.
   Project settings: `PurrRenderFeatures` (Project Settings > Graphics > URP > PURR).
2. **VGeo's sun clipmap as the provider** (done): `PurrSunShadow.IProvider`; the clipmap's pass runs right before the
   resolve with the camera's depth (the HDRP fork's after-depth work without HDRP's context); the page cache without
   HDRP's composite; range = the camera's shadow distance; the sun's angular diameter from the PURR settings (URP's
   lights have none); Clipmap mode draws nothing into URP's cascades.
3. **PURR Contact Shadows** (done): volume component with HDRP's parameters, HDRP's ray march on URP's depth texture.
4. **PURR HBAO** (done): the HDRP fork's HBAO (the same horizon search, parameters and quality presets) in the slot of
   URP's SSAO (`_ScreenSpaceOcclusionTexture`, `_SCREEN_SPACE_OCCLUSION`, `_AmbientOcclusionParam`; URP's SSAO feature
   steps aside), filtered by PURR: bilateral blur, temporal accumulation reprojected with the camera, depth-aware
   upsample from half resolution. The Bistro's shade: plants and recesses darken as in the HDRP fork (-0.1 .. -0.35 EV).
5. Then screen probes (small-scale GI occlusion) - the shaded areas under awnings.

Risks: the resolve rebuilds normals from depth (thin geometry at silhouettes may take a wrong neighbour); MSAA cameras
keep URP's own path; Forward+ without other depth users now pays a depth prepass.

## U7 — reflections, glass and anti-flicker (2026-09-30, the user's review of the café video)

Side by side with the HDRP fork the café on PURR had: no reflections of the scene (URP reflects its probes: the café's
realtime probe, the sky outside - the Vespa's chrome dark, its paint milky, the glasses invisible), glints "like a photo
flash" on chrome and glass, and the glasses blurred with the background by depth of field (transparent surfaces are not
in URP's depth).

1. **PURR Anti-Flicker** (done): the HDRP fork's PHRR Anti-Flicker - volume component `PURR/Anti-Flicker`; specular
   antialiasing in URP Lit's forward and GBuffer passes (`ShaderLibrary/PURR/PurrAntiFlicker.hlsl`: the shading
   normal's variance in the 2x2 quad, projected-space NDF filtering, global `_PurrSpecularAA` per camera - VGeo's resolve
   runs these passes); the firefly filter as the first post-processing pass (`PurrFireflyPass`, before depth of field and
   TAA). The HDRP fork's temporal anti-flicker (TAA's history strength) has no URP counterpart.
2. **PURR Reflections** (done): the HDRP fork's PHRR Reflections - volume component `PURR/Reflections`,
   `Runtime/PURR/Reflections`, `Shaders/PURR/Resources/PurrReflections.compute`: after the depth normals prepass a depth
   pyramid (HDRP's atlas layout) and, for pixels at least as smooth as the traced smoothness, HDRP's hi-Z screen trace
   against it with last frame's colour (PURR's own history: the colour before post-processing divided by the exposure,
   with mips; hits reprojected with last frame's matrix), where the screen has no answer an inline ray query against
   PURR's ray tracing scene lit like PURR GI's rays (sun + shadow ray, local lights, PURR GI's irradiance, emission; the
   sky cubemap on a miss); URP's `GlobalIllumination()` blends the result over the probes (`PurrReflectionsApply`). The
   depth normals pass writes the surface's smoothness into the normals texture's alpha (URP Lit: its constant, PURR/Lit:
   the mask map's). Forward / Forward+ only (deferred: TODO), DX12 with inline ray tracing.
3. **Glass** (done): PURR/Lit's transparent materials with Receive Reflections (HDRP's `_ReceivesSSRTransparent`) draw a
   prepass `PurrTransparentReflections` before the transparent pass into PURR's own targets and depth buffer (normal +
   smoothness, device depth of the frontmost receiver; clipped against the opaque depth), the same trace runs for them,
   and the transparent pass takes it where the fragment is that frontmost receiver (matching depth). Writing the
   receivers into the camera's depth, as HDRP's transparent depth prepass does, lost the glasses altogether: the forward
   vertex shader's depth does not match the depth normals vertex shader's bit for bit.
4. **Depth of field sees the glass** (done): the reflections' transparent pass writes the nearer of the opaque and the
   receivers' depth; PURR Cinematic depth of field reads it - a glass in focus stays sharp.

## U8 — the sky and the shadows' look (2026-09-30, the user's review: "the shadow looks broken")

Side by side with the HDRP fork and the path tracer (the café video's frame 510, the same camera and EV) PURR's street
shade was dark orange (sRGB 22 / 17 / 11; the HDRP fork 37 / 39 / 45, the path tracer blue-grey), the sun-to-shade
contrast about 2.5 x the HDRP fork's, so every shadow edge and the roofs' serrations read hard; under the Vespa a blotch,
its luggage rack one solid shadow.

1. **PURR Sky** (done): the sky's reflection cubemap of PURR GI's escaping rays, PURR Reflections' misses and URP's
   reflection fallback was `ReflectionProbe.defaultTexture` - the baked default reflection, only as current as the last
   lighting bake: the Bistro's showed a grey sky (zenith 750 / 700 / 730 nits against the HDRI's 4 600 / 5 900 / 8 300), so
   PURR GI had almost no sky (sky intensity x 4 changed nothing) and lit the shade with the orange bounce alone. PURR Sky
   (`Runtime/PURR/Sky/PurrSky.cs`, `Shaders/PURR/Resources/PurrSky.compute`) renders the skybox material into its own cube
   whenever the sky changes (material and properties, the sun, the size), box mips, then GGX-convolved mips for URP's
   roughness-to-mip mapping (filtered importance sampling, 64 samples) - HDRP's sky manager. Render features: PURR Sky, Sky
   Reflection Size (128). The street's shade: 18 / 19 / 23 blue-grey (B/R 1.3 as the path tracer's), 2.3 x brighter;
   still ~0.8 EV darker than the HDRP fork's there (TODO).
2. **Contact shadows per light** (done): HDRP's contact shadows are the light's opt-in (the Bistro's sun has them off);
   PURR applied them to the sun always - the ray march through the depth buffer filled the rack's gaps and blotched the
   ground under the scooter. `UniversalAdditionalLightData.purrContactShadows` (the light inspector's Contact Shadows
   (PURR), directional lights, off by default); the volume keeps the ray march's parameters.
3. **The café's interior** (UNaniteUnity): ORCA's interior file stands 0.24 m under the exterior (its floor 0.40 m, the
   street door's threshold 0.63 m) - lifted in BistroBuilder (`InteriorLift`), CafeLook and the café shots.

## U9 — the lamps' shadow cache (2026-09-30, next on the shadow plan)

The café's four ceiling lamps (point lights, soft shadows, 512 per cube face) cost 8.9 ms of GPU time at the café table
(21.5 against 12.6 ms without their shadows): VGeo's culling of 24 shadow views 2.7 ms, drawing URP's additional light
shadow atlas 2.5 ms, the soft shadow filter in the lighting ~1 ms, the rest around the culling. URP lays the atlas out anew
per camera and frame, sorted by the lights' distance to the camera - maps swap places as the camera moves, so a cache per
atlas rectangle would redraw them all along every moving shot.

* **PURR shadow cache** (`Runtime/PURR/Shadows/PurrShadowCache.cs`, the HDRP fork's PHRR shadow cache): each Game / Scene
  view camera keeps its own additional light shadow atlas (the URP asset's size) across frames and every light keeps its
  place in it (new lights get a free place, lights not laid out give theirs up least recently used first; when nothing
  fits, URP's own layout, drawn anew). A light unchanged for Shadow Cache Still Frames (8) keeps its maps: its casters are
  not culled (`ShadowCulling`: the light gets no split) and its slices are not drawn (`AdditionalLightsShadowCasterPass`);
  a slice drawn again is cleared first (`Hidden/PURR/ShadowSliceClear`, HDRP's ShadowClear). A map is reused only if it
  was drawn while the light was cached (casters culled for any camera: VGeo draws them at the map's own texel LOD,
  without the camera's caster frustum), with the same view, projection and bias. Invalidation: the light moves or changes
  (position, rotation, range, angle, near plane, shadow type, culling mask, rendering layers, the per-light switch), a
  caster changes within its range - VGeo's instance changes (`VgWorld.NotifyShadowCache`), MeshRenderers in a light's range
  polled every frame and scanned every 60 frames (new ones count as a change), skinned meshes there as moving every frame;
  `PurrShadowCache.RequestUpdate(light)` for what the cache cannot see. Play Mode and players.
* Settings: Project Settings > Graphics > URP > PURR: Lamp Shadow Cache (on), Shadow Cache Still Frames (8); the light
  inspector (point / spot): Cache Shadows (PURR) (on). Stats: `PurrShadowCache.CachedLights / SlicesRendered /
  SlicesReused / TotalUpdates`.
* Café table, 1080p, RTX 3060: GPU 21.1 -> 13.5 ms (12.7 without the lamps' shadows at all); VGeo's shadow view culling
  2.96 -> 0.23 ms, the atlas 2.44 -> 0 ms. The café video's shots in real time: streets 40 -> 59, Vespa 37 -> 52, fly-in
  42 -> 62, rack 43 -> 64 fps (the lamps' maps were drawn from the street too). Cached and uncached frames match (mean
  difference 2.2 / 255 against 2.8 between two frames of the same mode); a cube dropped among the tables and moved
  redrew the four lamps' maps (4 + 4 updates).
* Fixed on the way (the HDRP fork has it too): a renderer that appears in a cached light's range was only watched from
  the next scan on, never a change - its shadow was missing until something else redrew the light.

## U10 — antialiasing: PURR TAA (2026-09-30, the user: "better antialiasing later?" - put in the plan after the lamps)

Measured with `qglint.py` (the café's clips, the same camera path; sparkles per frame = one-frame spikes motion does not
explain) - fly-in / rack focus / Vespa / street:

| | fly-in | rack | Vespa | street |
|---|---|---|---|---|
| URP TAA (Very High) | 19 | 62 | 39 | 27 |
| STP at 100 % (URP asset: Upscaling Filter STP, Render Scale 1) | 95 | 12 | 152 | 266 |
| PURR TAA, HDRP's defaults (sharpen 0.5, anti-flicker 0.5) | 22 | 42 | 31 | 69 |
| PURR TAA, sharpen 0 | 12 | 42 | 23 | 28 |
| PURR TAA, anti-flicker 1 | 8 | 270 | 17 | 14 |
| **PURR TAA, sharpen 0, anti-flicker 0.75 (default)** | **7** | **35** | **19** | **14** |
| the HDRP fork (U7 era) | 14 | 6 | 6 | 8 |

* **STP** works at 100 % render scale on URP 17 already (a game camera with STP counts as upscaling even at scale 1): sharper
  than TAA but far more sparkle in the street and at the Vespa - left as the URP asset's option, not the default.
* **PURR TAA** (`Runtime/PURR/PostProcess/PurrTemporalAA.cs`, `ShaderLibrary/PURR/PurrTemporalAA.hlsl`, `Hidden/PURR/TemporalAA`):
  HDRP's TAA (the High tier) in the slot of URP's TAA resolve, with URP's jitter, motion vectors and depth: YCoCg in a
  Reinhard-weighted space, bicubic history with HDRP's history sharpening (optional anti-ringing), Blackman-Harris central
  filter from URP's jitter, the variance box widened by anti-flicker where the temporal contrast is high (less while
  moving), HDRP's history-contrast blend and motion-dependent blend factor, speed rejection against last frame's motion
  length, depth-dilated motion vectors; result, history and motion length written in one pass (MRT, own ping-pong
  history per camera - URP's TAA blits the history again). 0.22 ms at 1080p (URP's TAA 0.25 ms + its history copy).
  XR cameras keep URP's TAA.
* Settings: Project Settings > Graphics > URP > PURR: PURR TAA (on; off = URP's TAA and the camera's preset); volume
  component PURR/Temporal Anti-aliasing: sharpen strength (0), history sharpening (0.35), anti-flicker (0.75), speed
  rejection (0), anti-ringing (off), base blend factor (0.875). HDRP's defaults differ in sharpening (0.5) and anti-flicker
  (0.5): URP runs TAA after depth of field, where HDRP's sharpening multiplied the street's sparkle; anti-flicker 1 trails
  in the rack focus.

## U11 — fog: PURR Fog (2026-09-30, the street's haze of the HDRP fork)

The HDRP fork's Bistro has HDRP's fog without volumetrics (the café look: mean free path 1800 m, 60 m high, the sky's
colour); PURR had none. **PURR Fog** (`Runtime/PURR/Fog`, `Hidden/PURR/Fog`): HDRP's distant fog - Core's
`OpticalDepthHeightFog` along the view ray (homogeneous below Base Height, 0.1 % density at Maximum Height), in-scattered
light = the GGX-filtered sky cubemap (PURR Sky) in the view direction at a mip that sharpens with the distance (Uncharted
4's mip sky fog) or a constant colour, pre-exposed with PURR's exposure; one full-screen pass blended over the opaque
objects and the sky before the transparent ones (HDRP's opaque fog pass; transparent objects are not fogged themselves).
Settings: PURR Fog in the PURR render features (on); volume component PURR/Fog with HDRP's parameters and defaults (off
until a volume enables it). The café look (UNaniteUnity, PURR) adds a global haze volume (1800 m, 60 m) and no haze in
the café, as on HDRP.

Frame 510 of the café track at the HDRP track's EV (sRGB means): sunlit street 160 / 142 / 119 (the HDRP fork 159 / 144 /
122 - the same), street shade 22.7 / 23.7 / 28.6 -> 26.8 / 28.0 / 32.5 with the haze (the HDRP fork 36.8 / 39.3 / 45.2):
the remaining 0.5 EV of the shade is the indirect light (next: PURR GI against PHRR GI at a street point).

## U12 — the opaque pass: overdraw, PURR GI at half resolution (2026-09-30)

After the lamps' shadow cache the café still ran at 52-64 fps (the HDRP fork 75-92). The Vespa shot at 1080p: GPU
18.4 ms, of it URP's forward opaque pass 9.7 ms - 7 ms of them PURR GI (9.6 -> 2.6 ms with PURR GI off).

* **Overdraw, not the lookup**: the renderer (Forward+) had depth priming off - the opaque pass shaded every overdrawn
  fragment in full, PURR GI's probe lookup (2 x 8 probes in up to two cascades, diffuse and the rough reflection) and the
  lights included, although the depth normals prepass (HBAO, PURR Reflections) had the final depth already. **Depth
  Priming Mode Forced** on the renderer (ZTest Equal against the prepass): the opaque pass 10.35 -> 3.57 ms, the frame
  19.4 -> 12.5 ms; frames identical (street and Vespa: mean difference 0.37 / 255, no holes, VGeo included). A URP
  renderer setting: UNaniteUnity's PURR renderer and its project setup set it (PURR's documentation recommends it).
* **PURR GI at half resolution** (`Runtime/PURR/GI/PurrGIScreenPass.cs`, `PurrGIScreen.compute`, `PurrGIScreen.hlsl`; the
  HDRP fork's PhrrGIScreen): the lookup once per 2 x 2 pixels after the prepass, interpolated by depth and normal in
  `PurrGIApply` (opaque pixels; the pixel from the world position, as full-screen resolves such as VGeo's pass their own
  screen coordinates). With depth priming it saves ~0.1 ms at 1080p: off by default as in the HDRP fork (render feature
  GI Half Resolution, experimental; `PurrGI.halfResolutionEnabled` for A/B).
* **Global vector arrays do not reach compute shaders**: PURR GI's lookup (PurrGIIrradiance) reads the cascades and scroll
  offsets from arrays - in a kernel they were zeros. `PurrGI.BindLookup` binds the lookup's state to a kernel; the
  half-resolution resolve and **PURR Reflections' hits** use it (their indirect light was missing: reflected shade was lit
  by the sun and the lamps only). (Global textures and vectors do reach compute shaders.)
* The café's real-time frame rates (1080p, RTX 3060, median per shot): streets 70, Vespa 72, fly-in 69, rack 71 fps (after
  the shadow cache 59 / 52 / 62 / 64, before it 40 / 37 / 42 / 43; the HDRP fork 92 / 89 / 80 / 75). The CPU's frame
  (~14 ms) is now above the GPU's (~13 ms).

## U13 - the café's feedback, the desert, compute skinning (2026-09-30)

User feedback on the café video v3: bottles seen through the door as black cut-outs and a veil that pops off at the door,
bottle outlines glinting, the painting behind the vase "flickering from the light"; flythroughs of the desert too; take
compute skinning into the plan ("skinning in compute, compact mesh format, traditional mesh; meshlets gain nothing
without culling, and culling skinned clusters is brittle").

* **PURR Fog on transparent surfaces** (`ShaderLibrary/PURR/PurrFog.hlsl`, `PurrFogTransparent` after URP's MixFog in Lit,
  Simple Lit, Unlit, the particles' and Shader Graph's forward passes; premultiplied alpha scales the in-scatter): the
  street's haze veiled the room behind the door (as in the HDRP fork and the path tracer: the shelf ~48 / 255), but the
  glass bottles, drawn after the fog pass, were not fogged - black silhouettes on a grey shelf. The fog pass's globals
  stay set for the transparents (PurrGlobalsPass resets them per camera).
* **The fog's mean free path blends in density** (`PurrMeanFreePathParameter`): blended linearly, a room's 100 km over the
  street's 1800 m had lost 80 % of the haze a tenth of the way in (v3: the doorway's brightness 39 -> 20 in one frame);
  the café's fog volume blends over 3 m (CafeLook.fogBlendDistance): v4 goes 28 -> 21 over 20 frames.
* **Specular AA of the reflections' smoothness**: PURR Reflections traced the depth normals pass's raw smoothness - thin
  curved glass (stemware and bottles at the bar) reflected sub-pixel lamps sharp: the rack shot's sparkles 11 -> 2-3
  per frame (qglint). PURR Anti-Flicker's specular AA now filters that smoothness too (LitDepthNormalsPass.hlsl). The
  fly-in's bottles near the lamps (~15 / frame) are at the HDRP fork's level (25 / 25 on the same frames).
* **Light Radius Specular** (render feature, on): point and spot lights' specular from spheres of Light.shapeRadius (the
  GGX lobe widened by half the subtended angle, in quadrature; UE's source radius, HDRP's max smoothness). Neutral for the
  sparkle count; the lamps' highlights get their size. Forward / Forward+ (the radius rides in the spot direction's w).
* **PURR GI "breathing"**: with a still camera the café's indirect light wandered +-5 % over seconds (the few of 64 rays
  that find the door and the lamp-lit walls, integrated by the hysteresis). Decorrelated Rays (a rotation per probe, the
  GI volume's new setting, on) did not change it measurably; 128 rays / 0.98 hysteresis in the café's volume did
  (2.6 x less, +0.27 ms). The rays' texture is allocated at the widest (256) so volumes blending ray counts do not
  re-create it every frame.
* **The desert** = the quarry sample on PURR (`M14_Quarry_PURR.unity`, `PurrProjectSetup.SetupQuarry`): **PURR/Skybox
  Physical** (new: HDRP's Physically Based Sky in spirit - Rayleigh, Mie, ozone, single scattering with Schüler's Chapman
  approximation for the sun's transmittance, an isotropic multiple-scattering term, the sun's disk outside PURR Sky's
  capture; the sun from `_PurrSkySun*` set by PurrSky; HDRP's Lux mode as Intensity: 20 000 lux at the quarry's sun) and
  **VGeo's terrain resolve on URP** (`Hidden/VGeo/URP/TerrainLitResolve`: the terrain was white - the resolve was
  HDRP-only - now HDRP TerrainLit's 8-layer splat blend with height blending, mask and normal maps, the heightmap's
  per-pixel normal, URP's forward lighting; its VgTerrainBaseMap pass bakes the fallback's base map). Shots (stool, rack
  focus, camp, ruin, plants, a descent into and a flight through the quarry, overview) in quarry_shots.txt; qcafe.py
  --scene; CafeCineDirector.cafeLook.
* **PURR Skinning** (`Runtime/PURR/Skinning/PurrSkinnedMesh.cs`, `PurrSkinning.compute`, render feature PURR Skinning):
  a SkinnedMeshRenderer skinned in compute from a compact vertex format and drawn as a traditional mesh by a MeshRenderer
  of its own - rest vertices 32 bytes (Unity's skinned vertex with its skin ~80), sparse blend shapes (16 bytes per moved
  vertex, only the shapes with a weight, fixed-point atomics), linear blend skinning, the draw mesh's per-vertex motion
  for URP's precomputed velocity (TAA / motion blur). The compact data bakes in Edit Mode (Play Mode may not read meshes
  without Read/Write). First run: the Starter Assets robot (33 153 vertices, 68 bones) skins and draws.

## U14 - lines on walls in the shade, defocused glints, the desert's colour, skinning measured (2026-10-01)

User feedback on the café v4 and desert videos: bright lines on walls in the shade ("sun glints"), glints of an out-of-focus
bucket rim flickering, the desert looking like a drought next to the HDRP fork's yellower, more saturated light; then the
kerb and the cornices still lit after the first fix; finish skinning, CPU / GPU time and FPS, GI in the shade, a 2 x 2
comparison of URP and PURR with and without VGeo; own icons for PURR's components.

* **Back Face Shadowing** (render feature, 0.1): geometry facing away from a light is in its own shadow whatever its normal
  map says (UniversalFragmentPBR, main and additional lights, the tangent frame's vertex normal). The Bistro's facades facing
  away from the sun lit the upper lips of their normal-mapped joints: a shadow map holds no occluder for a surface's own
  back face. Proven by the sun at 0.001 x for one frame (the lines vanished, GI unchanged).
* **Kerbs, cornices, sills** in the same shade (real geometry facing the sun): the sun clipmap's normal offset (1 texel,
  3 cm at 40 m) stepped over the only occluder, the wall right above them (debug mode 2 without the offset: gone, but the
  awning self-shadowed). Fixed by **PURR Contact Shadows for the sun** (per light; PurrProjectSetup.SunContactShadows, the
  Bistro and quarry scenes): the screen-space ray finds the wall; +0.2 ms, the café's glint probe unchanged.
* **Specular Horizon Occlusion** (render feature, 1): HDRP Lit's GetHorizonOcclusion on the indirect specular.
* **TAA Before Depth of Field** (render feature, on): HDRP's order for PURR Cinematic depth of field - blurred before TAA,
  each frame's aliased highlights became flickering bokeh (quarry rack shot: bucket rim sparkles 21 -> 1 per frame; café
  rack focus 34 -> 0, fly-in blotches lower; the in-focus silhouettes' 1-pixel fringe is the price).
* **The desert's colour**: HDRP's quarry sky was intensity mode Exposure at 0 EV (physical), not 20 000 lux - PURR's sky was
  4.2 x too bright, its blue light filled the shade and the exposure dimmed the sunlit sand. PURR/Skybox Physical now also
  attenuates directional lights through its atmosphere (Attenuate Sun Light: PurrSky.SunTransmittance for URP's light
  constants, PURR GI and PURR Reflections; HDRP does the same), scatters the light's own colour and has HDRP's aerosols
  (9 + 1 / Mm). The HDRP fork's camp / ruin frames: sand 129 / 91 / 43 vs PURR 118 / 80 / 37, sky 80 / 95 / 92 vs 76 / 89 / 81.
* **PURR Skinning** batched: one Burst job for every instance's bones into one buffer, one command buffer in the context,
  36-byte dynamic vertex stream (snorm16 normal / tangent) with a static uv stream, motion from last frame's bones, packed
  16-bit atomics for blend shapes. SkinBench (64 robots, 2.1 M vertices): GPU skinning 1.6 -> 0.9 ms; frame 5.1 ms vs
  SkinnedMeshRenderer 4.8 ms; with 64 blend shapes (16 animated) each 6.5 ms vs 10.3 ms (Unity's blend shapes cost CPU);
  256 robots 15.5 vs 14.4 ms; images identical; motion vectors verified (TAA's motion copy: the moving robot's pixels move).
* **Icons** for PURR's components (Editor/PURR/Icons, PURR~/Tools/make_icons.py, VGeo's style).
* CPU: in the editor PURR's own rendering costs ~2.5 ms of the main thread (Bistro street); the editor's UI (UIR.DrawChain)
  8-9 ms and the wait for the GPU dominate - player builds are the place to measure CPU. GPU 13 ms at 1080p (street): the
  forward opaque pass 4 ms (PURR GI's lookup ~1.9 of it: GI off), sun shadows 1.1-1.3, GI update 0.85, depth normals 0.8,
  HBAO 0.7, VGeo 1.6. The lookup now shares the probe weights of the diffuse and the rough reflection's irradiance (fewer
  fetches, no measurable gain: not fetch-bound). GI in the shade: 55 % sky, 45 % bounce at the street's facade; relative to
  the sunlit ground PURR's shade is 64 % of the HDRP fork's (both far below the path tracer's frames - open).
* PurrRenderFeatures.stockUrp (tools: every PURR feature off - URP's own passes) for the quarry's 2 x 2 video with and without
  VGeo (quarry_2x2.py); without VGeo PURR GI stays off: its ray tracing scene rebuilt from the raw meshes hung the GPU.

## U15 - PURR Volumetric Clouds (2026-10-16, the user: "clouds as a feature, carry over HDRP's features")

After the Quest work (VGeoQuest) the user asked to go back to porting HDRP's features to PURR, clouds first. Version 17.4.16.

Plan - HDRP's volumetric clouds (VolumetricCloudsUtilities.hlsl: the cloud model and its lighting kept as they are), its
own passes on URP:
* **Volume component** `PURR/Volumetric Clouds`: HDRP's parameters of the Simple and Manual modes - presets (Sparse, Cloudy,
  Overcast, Stormy, Custom) and the Quality mode's micro erosion, altitude and range, density / erosion / AO curves (baked
  into a 64-texel LUT as HDRP), shape and erosion factor / scale / offset, scattering tint, powder, multi-scattering,
  ambient and sun dimmers, wind (km/h, orientation, per-layer speed multipliers, vertical speeds), steps, temporal
  accumulation, a cloud map and LUT for Manual. Advanced mode (cumulus / alto-stratus / cumulonimbus maps): later.
* **Trace** (compute, half resolution, every pixel each frame - no checkerboard): HDRP's TraceVolumetricRay against the
  farthest scene depth of its 2 x 2 pixels (sky pixels win: no halo of missing clouds around silhouettes), the start
  jittered per frame (interleaved gradient noise with a frame offset - PURR has no blue-noise sequence). Output: lighting
  (pre-exposed) and transmittance, the mean cloud distance.
* **Lighting**: the sun is URP's main light (`_MainLightColor` x pi: PURR's lights are pre-exposed lux / pi and already
  attenuated by PURR/Skybox Physical's atmosphere, so no EvaluateSunColorAttenuation); the ambient term from PURR Sky's
  convolved cubemap (`_GlossyEnvironmentCubeMap`, its blurriest mip straight up and down) instead of HDRP's SH probe with
  the Cornette-Shanks convolution, times PURR's exposure.
* **Planet**: centre (0, -R, 0) in world space (URP has no camera-relative rendering), R = 6378.1 km (HDRP's default).
* **Temporal accumulation** (half resolution): the history reprojected with the mean cloud distance into the previous
  frame's view-projection (the sky has no motion vectors - HDRP's EvaluateCloudMotionVectors), clamped to the 3 x 3
  neighbourhood (HDRP's ghosting reduction), blended by the volume's factor; reset when the sun turns more than a few
  degrees. Per camera ping-pong histories (as PURR HBAO).
* **Composite** (full resolution, after the skybox, before PURR Fog and the transparent objects): bilinear upsample of
  the accumulated clouds, rejected where the scene is nearer than the clouds (HDRP's manual z test), blended as colour x
  transmittance + lighting; PURR Fog then fogs the clouds as the sky. HDRP's perceptual blending (transmittance in
  tonemapped space near the sun) as an option.
* Render feature switch "PURR Volumetric Clouds" (Project Settings > Graphics > URP > PURR).

Risks: the trace's cost at 1080p (HDRP: 64 primary x 6 light steps at quarter resolution with checkerboard ~1 ms on an
RTX 3060) - half resolution without checkerboard is 4 x the rays: quality setting to drop to quarter resolution if it is
too slow; the clouds in reflections / PURR GI's sky (PURR Sky captures the skybox material only) and cloud shadows on the
ground - next steps, not this one; XR: single-pass instanced needs TEXTURE2D_X - first version for non-XR cameras.

Done (first version): Runtime/PURR/Clouds (volume component, pass), Shaders/PURR/Resources/PurrClouds.compute (Trace,
Temporal), PurrCloudsComposite.shader, HDRP's noise textures and LUT copied (new GUIDs). Simple mode (presets, Quality's
micro erosion) and Manual mode (cloud map, LUT). The trace's ray moves within its pixels per frame (R2): without it the
clouds near the horizon - smaller than a trace pixel - aliased into fixed blocks. Test scene (AgentScripts/CloudsTest.cs in
UNaniteUnity): Cloudy / Stormy / Overcast / Sparse look as HDRP's, the block in front cuts them cleanly. The first test
render hung the GPU once (TDR: both open editors went down) - not reproduced since; the march loop has a hard iteration
bound now. Cost not measured yet (the editor's frame is CPU-bound, ~5 ms with or without clouds at 1080p). Next: GPU time
in a player, cloud shadows on the ground, the clouds in PURR Sky's cubemap (reflections, GI), perceptual blending near the
sun, XR.

Step 2 (17.4.17) - the clouds' shadow: PurrCloudShadowPass (before the depth prepass) traces HDRP's clouds shadow (16 cheap
density steps through the layer along the sun, per texel of a square of Shadow Distance around the camera in the light's
axes, 3 x 3 filtered) into a per-camera texture; PURR Sun Shadows' resolve multiplies the screen-space shadow by it (fading
out at the square's edge). Not through URP's main light cookie: VGeo's resolves have no _LIGHT_COOKIES variant (the
screen-space shadow they already read). URP's lighting faded the screen-space shadow at the URP asset's shadow distance
(150 m in UNaniteUnity) - the clouds' shadow vanished beyond it: the resolve now applies that fade to the geometry's shadow
and URP's lighting reads the screen-space shadow as it is (Shadows.hlsl, MainLightShadow). Transparent objects get no cloud
shadow (they keep URP's cascades). Demo: UNaniteUnity AgentScripts/CloudsDemo.cs (Assets/UNaniteTest/PURR/Clouds/CloudsDemo.unity).

Step 3 (17.4.18) - the clouds in PURR Sky: PurrSky.Update draws the skybox into its capture, then PurrClouds.RenderIntoSky
traces the volume's clouds (the default volume stack: the last camera's) per cube texel from the main camera's position
(kernel Sky, the convolution's face array as scratch, copied back into the capture's mip 0), unexposed physical units; the
GGX convolution follows. The sky's hash includes the clouds' parameters, the wind offset in steps of 200 m and the
viewpoint in steps of 500 m: with wind the sky is captured again every few seconds, not every frame. Checked with a mirror
ball in CloudsDemo (the clouds behind the camera in its reflection).

Step 4 (17.4.19) - HDRP's perceptual blending (volume: Perceptual Blending, 1 as HDRP): the composite reads a copy of the
camera colour and applies the transmittance in tonemapped space of its luminance (EvaluateFinalTransmittance). GPU cost
(UNaniteUnity AgentScripts/tools/clouds_qab.py: qab.py's GpuPassProfile in one Play Mode session, CloudsDemo, 1920 x 1080,
RTX 3060): trace + temporal 0.506 ms half resolution / 0.249 quarter / 0.634 Stormy; composite 0.055; the clouds' shadow
0.033, and PURR Sun Shadows' resolve 0.055 where only the clouds need it - ~0.65 ms in all at half resolution (HDRP's
quarter-resolution clouds ~1 ms on the same GPU). Not done: XR (parked with VR), cloud shadows on transparent objects.

## U16 - HDRP feature audit: decals (2026-10-16)

The user's list after the clouds: "decals - do they work?". URP's Decal renderer feature with PURR's shaders, checked in
UNaniteUnity with AgentScripts/DecalTest.cs (a test-only Decal feature added to PURR_Renderer and removed again - the
project's renderer has none; a PURR/Lit and a URP Lit plane side by side under one Shader Graphs/Decal projector, red-pixel
counts of both halves):
* DBuffer, Forward+: PURR/Lit as URP Lit; a VGeo rock (Rock_C_01, VGeo's PURR/Lit resolve) receives the decal.
* Screen Space, Forward+: 29 818 vs 29 760 red pixels (PURR/Lit / URP Lit).
* DBuffer, Deferred: PURR/Lit and the VGeo rock (GBuffer resolve) receive it.
* VGeo's terrain resolve had no _DBUFFER variants: added (ApplyDecal before the lighting, as URP's TerrainLit) - the
  variant compiles (AgentScripts/CompileVariant.cs); not yet seen on a VGeo terrain in a scene.
Pitfall for tools: EditorSceneManager.NewScene unloads unused objects - a renderer feature made by CreateInstance before it
is destroyed (the renderer then holds null: no decals at all). 17.4.20.

## U17 - PURR Reflections in deferred (2026-10-16)

PURR Reflections were forward-only (SettingsFor returned null for deferred renderers). URP's deferred path evaluates the
reflections in the GBuffer pass (LitGBufferPass: GlobalIllumination() into the GBuffer's GI target), so the traced
reflection must exist before the GBuffer - and URP already provides that: a pass with a Normal input before
AfterRenderingGbuffer makes it draw a full depth normals prepass in deferred (UniversalRendererRenderGraph:
AllowPartialDepthNormalsPrepass is false), PURR/Lit's DepthNormals writes normal + smoothness, the opaque trace runs at
AfterRenderingPrePasses + 3 as in forward. The exclusion is gone. Test (UNaniteUnity AgentScripts/ReflTest.cs +
tools/refl_runs.py: a mirror-smooth PURR/Lit floor under three emissive cubes, the renderer switched for the test): the
floor's mean colour below the cubes 0.111 / 0.138 / 0.184 -> 0.122 / 0.142 / 0.182 with reflections in Forward+, 0.112 /
0.139 / 0.184 -> 0.123 / 0.142 / 0.183 in deferred - the same reflection. Cost in deferred: the depth normals prepass
(only while PURR Reflections run). 17.4.21.

## U18 - PURR Volumetric Fog (2026-10-16, the user's list: "volumetric fog")

HDRP's volumetric fog on URP, as part of PURR Fog (Volumetric Fog and its parameters: albedo, anisotropy, distance, slice
distribution uniformity, light / ambient dimmers, voxel size, slices, history weight):
* PurrVolumetricFog.compute (kernel Column, one thread per 8 x 8 pixel column): per slice (HDRP's
  EncodeLogarithmicDepthGeneralized distribution, c = 2 - 2 x uniformity) PURR Fog's medium (homogeneous below Base
  Height, exponential above - OpticalDepthHeightFog's) at a jittered point (R2 in the column, interleaved gradient noise
  along the ray), lit by the main light (pre-exposed lux as PURR's lights, through PURR/Skybox Physical's atmosphere) x
  Henyey-Greenstein phase x URP's cascade shadow (its globals, hard compare - no derivatives in compute) plus PURR Sky's
  mean radiance (6 directions of the blurriest mip); the radiance blended with the previous frame's at the reprojected
  point (history weight 0.9); integrated as HDRP (transmittance x scattering x radiance x the interval's transmittance
  integral), clipped at the depth buffer's geometry; per slice the in-scattered light and transmittance to its far end.
* PurrFog.hlsl: PurrFogEvaluateScreen samples it (texel i = the fog to slice i's end) up to the range and continues with
  the analytic fog behind it; the fog pass and transparent surfaces (PurrFogTransparent) use it.
* Test (UNaniteUnity AgentScripts/FogTest.cs, scene Assets/UNaniteTest/PURR/Fog/FogDemo.unity: a low sun behind a
  colonnade): the forward-scattering glow around the sun and the pillars' shadows in the fog. GPU at 1920 x 1080 (RTX 3060,
  tools/fog_qab.py): 0.246 ms (8 px, 64 slices), 0.636 (4 px), 0.528 (128 slices); PURR Fog's pass unchanged (0.07).
Step 2 (17.4.23) - point and spot lights: the 32 nearest that reach into the volumetric range, gathered when the pass
is enqueued (UniversalRenderPipeline.InitializeLightConstants_Common: PURR's units, URP's distance / angle attenuation;
x pi as for the sun), per froxel with the Henyey-Greenstein phase, no shadows; Volumetric Local Lights Dimmer. Gathering
them while recording broke the frame (black): Forward+'s TilingJob / ZBinningJob were still using the visible lights.
Night test (FogTest lamps): glows around the lamps, the spot light's cone in the fog.
Next: the lamps' shadows in the fog, VGeo's sun clipmap shadow beyond the cascades, local fog volumes, the XY filter
(HDRP's VolumetricLightingFiltering).
Step 3 (U29, 17.4.34) - the lamps' shadows (URP's additional light shadow atlas).
Step 4 (U30, 17.4.35) - the sun's shadow as PURR Sun Shadows resolves it: VGeo's clipmap (one tap, no normal offset)
where it has a page, URP's cascades elsewhere (in Clipmap mode the cascades hold no VGeo: the fog was lit through the
walls), times the clouds' shadow. Bistro street with a low sun (UNaniteUnity AgentScripts/FogClip.cs, tools/fog_clip.py,
fog_clip_ab.py = HEAD vs working tree): the shaded street's fog is dark, only the sunlit end glows. +0.05 ms
(tools/fog_clip_qab.py: 0.231 -> 0.283).
Step 5 (U31, 17.4.36) - PURR Local Volumetric Fog (HDRP's Local Volumetric Fog, additive): boxes (transform x Size, Mean
Free Path, Albedo, Blend Distance from the faces, Distance Fade) summed into the froxels' extinction and scattering, up
to 32 nearest the camera (6 float4 each: world -> unit cube, medium, face fade, distance fade). Demo LocalFogDemo.unity
(FogTest.cs localFog): mist band, orange cloud, tilted blue slab; +0.03 ms for 3 boxes (tools/fog_local_qab.py).
Sharp faces (blend below the froxel size) show the 8 px froxel steps - as in HDRP. Next: the 3D density mask (HDRP's
texture atlas), the XY filter.

## U19 - PURR Ray-Traced Shadows (2026-10-16, the user: "ray tracing - do we have it?")

PURR had inline ray tracing for GI and reflections only. HDRP's ray-traced directional shadow on URP: volume component
PURR/Ray-Traced Shadows (mode Replace / Combine, rays per pixel, max distance, normal bias, temporal accumulation, denoise).
PurrRtShadows.compute: Trace (full resolution, from the depth buffer's surface + the depth normals prepass' normal, rays
through PurrRtScene's PurrRtOccluded - alpha-tested geometry included - within the cone of the project's Sun Angular
Diameter, R2 per frame rotated per pixel), Temporal (reprojected by the camera, depth rejection), Blur (bilateral 7 taps x
2). The pass runs before PURR Sun Shadows' resolve (forward: AfterRenderingPrePasses; deferred: AfterRenderingGbuffer,
enqueued first), the resolve uses it after the shadow maps' fade (it reaches any distance), before contact shadows and the
clouds' shadow. Test (UNaniteUnity AgentScripts/RtShadowTest.cs, Assets/UNaniteTest/PURR/RtShadows/RtShadowsDemo.unity:
towers 20-400 m, a fence, low sun): the penumbrae widen with the distance to the occluder, the far towers' shadows reach
the horizon. GPU at 1920 x 1080 (tools/rts_qab.py): 0.458 ms 1 ray (denoised), 1.301 ms 4 rays, 0.388 without the filter.
Not yet: the Bistro / VGeo scenes (the RT scene's VGeo proxies are coarse: their shadows would be the proxies'), RTAO.
17.4.24.

## U20 - PURR Ray-Traced Ambient Occlusion (2026-10-16)

HDRP's RTAO on URP: volume component PURR/Ray-Traced Ambient Occlusion (intensity, direct lighting strength, radius, rays,
normal bias, temporal accumulation). PurrRtShadows.compute's TraceAO (cosine-distributed rays over the depth normals'
hemisphere, R2 per frame rotated per pixel, occluded within the radius), the shadows' Temporal and Blur, FinalAO
(visibility ^ intensity into an R8 _ScreenSpaceOcclusionTexture, URP's SSAO keyword and _AmbientOcclusionParam as PURR
HBAO). It takes PURR HBAO's slot (same events) and URP's SSAO feature steps aside (PurrPasses.HbaoReplacesSsao). Test
(AgentScripts/RtaoTest.cs: boxes, gaps, an overhang under a dim sun): the gaps between slabs and the contacts darken as the
screen cannot show (URP's SSAO in the same scene: thin rims). GPU at 1920 x 1080 (tools/rtao_qab.py, the RT shadows demo):
0.655 ms 2 rays, 1.118 ms 4 rays (URP's SSAO 0.331). 17.4.25.

## U21 - shadow rays through VGeo's proxies (2026-10-16, found while shooting the PURR 0.25 video)

The quarry video (UNaniteUnity tools/purr_features_video.py: URP vs PURR 0.25, plates; Downloads/UNanite/PURR_Features_0.25)
showed PURR Ray-Traced Shadows drawing black sharp-edged blots in the dunes' hollows: VGeo puts each mesh into PURR's ray
tracing scene as a proxy (the finest uniform cut with at most purrGIProxyTriangles triangles; the terrain tiles' root cuts
have ~25 k), and the terrain's proxy lies above the rendered surface in the hollows - the shadow rays started under it and
hit it. PURR RTAO hit it too (almost every AO ray ended at t ~ 0, which is why it cost nothing there).
Tried: (1) the proxy's error bound (VgProxy.Extract) per geometry, proxies non-opaque, PurrRtOccluded skipping back-face
candidates closer than error x scale / cos - correct, but non-opaque proxies made every GI ray run the candidate loop
(quarry frame 17.7 -> 34.9 ms); (2) the same skip with RAY_FLAG_FORCE_NON_OPAQUE on the shadow rays only - the same
cost as (3). (3), kept: PurrRtScene.GeometryFlags.Proxy (VGeo sets it when the cut's error > 0), single-sided proxies built
with enableTriangleCulling, PurrRtOccluded traces with RAY_FLAG_CULL_BACK_FACING_TRIANGLES; GI / reflection closest-hit rays
do not cull. Result: no blots, wall and rock shadows kept. GPU at 1920 x 1080 in the quarry (tools/quarry_feat_qab.py,
descent pose): PURR RTAO 2 rays 17.7 ms, PURR Ray-Traced Shadows 1 ray 8.3 ms - the rays' real cost in a 183 M triangle
scene (~230 M rays/s); the demo scene's 0.46 / 0.66 ms were a trivial BVH. Next for RT effects: half resolution and fewer
rays for RTAO, a ray budget per frame. Pitfall: the P4 note (culling on every instance, a GPU hang in the HDRP fork) - watch
for hangs. 17.4.26.

## U22 - half resolution ray-traced shadows and AO (2026-10-16)

U21 showed the real cost of the RT effects in a big scene (quarry, 183 M instanced triangles). Both components got Full
Resolution (default off, HDRP's RTAO default): PurrRtShadows.compute's Trace / TraceAO / Temporal / Blur run on a grid of
(w+1)/2 x (h+1)/2 cells (_PurrRtsSize: the grid, _PurrRtsFull: the camera's size and pixels per cell; CellPixel: the 2 x 2
block's top-left pixel, whose depth and normal the rays start from), the new Upsample kernel returns every pixel the
2 x 2 nearest cells weighted bilinear x exp(-32 x relative depth difference), the closest in depth when none matches
(thin objects). RT shadows keep a full-resolution result texture for the sun shadows' resolve; RTAO upsamples into a
transient texture before FinalAO. GPU at 1920 x 1080 in the quarry (tools/quarry_feat_qab.py, descent pose): RTAO 2 rays
half 6.39 / full 18.05 ms, RT shadows 1 ray half 3.60 / full 11.21 ms; frame with GI, clouds, fog, RTAO half 28.2 ms.
Stills (barrels, the stool's thin legs) show no upsampling seams. 17.4.27.

## U23 - PURR GI Screen Probes (2026-10-17, the list: "screen probes from the HDRP fork")

Port of PHRR's screen probes (PhrrGIScreenProbes.compute / .hlsl, HDRenderPipeline.PhrrGIScreen.cs): Shaders/PURR/Resources/
PurrGI/PurrGIScreenProbes.compute (ScreenProbeTrace: group = probe, 32 rays, PurrGIRayRadiance, L1 SH reduce in groupshared,
history + world-probe prior, firefly clamp 8 x; ScreenProbeFilter 5 x 5), ShaderLibrary/PURR/GI/PurrGIScreenProbes.hlsl,
PurrGIScreen.compute's gather (SH where the probes match, world probes below weight 0.6, reflections dimmed by the probes'
occlusion), PurrGIScreenPass (persistent probe textures x 2, trace + filter + resolve in one unsafe pass), PurrGI.BindHitShading
(sun, sky, ambient probe, RT scene, lights, lookup for any ray kernel), volume parameter Screen Probes (implies the
half-resolution resolve). URP draws motion vectors after the opaque pass: the history is reprojected by last frame's
view-projection (static scenes). Stills (UNaniteUnity tools/sp_ab.py, café shots): the café interior gets the bounce
occlusion under tables and chairs, shaded facades darker - moderate, as in the HDRP fork. GPU (tools/gi_sp_qab.py, 1080p):
Bistro frame 19.7 -> 22.6 ms (pass 3.4 ms), quarry 20.2 -> 25.1 ms (5.3 ms). Found: the render feature GI Half Resolution
set at runtime did not enqueue the resolve in either scene, and with the screen probes' resolve the opaque pass got only
0.5 ms cheaper (quarry: 6.3 ms with GI vs 2.5 ms without) - to investigate.
Also: 17.4.26's enableTriangleCulling on VGeo's proxies hung the GPU entering Play Mode in the Bistro (fence timeout,
device removed) - PurrRtOccluded skips their back faces in the shader instead (RAY_FLAG_FORCE_NON_OPAQUE). 17.4.28.

## U24 - penumbra-aware RT shadow filter; the depth of field's contour shimmer (2026-10-17, the user's review of the 0.27 video)

The user: RT shadows "terrible, too blurry", contours of the defocused background shimmer, 30 fps too slow.
Shadows: Trace keeps the mean occluder distance (z of the RGBA16 textures; Temporal accumulates it), Blur (_PurrRtsBlur.x
= 1 for the shadows) weights its 7 taps by a gaussian of sigma = max(0.25, 0.5 x penumbra in grid cells), the penumbra
= occluder distance x 2 tan(sun angular radius) / (2 depth tan(fov/2) / height x cell size). Stills (barrels, camp shot):
contact shadows visibly sharper, the rocks' far shadows still soft. Note: on the stool shot the shadow lies behind the
focus plane (85 mm f/1.8): the depth of field blurs it too.
Contour shimmer (UNaniteUnity tools/flick_frames.py: mean |second time difference| per pixel, top 1 %): the same with
and without RT shadows / RTAO (0.25 vs 0.27 video: 2.37 / 2.59) - it is PURR Cinematic depth of field after PURR TAA:
the depth stays TAA-jittered, a 1-pixel band at in-focus silhouettes flips between sharp and blurred. Tried a CoC history
in Combine (reprojected, clamped to the 3x3 CoC range): worse (2.43 -> 3.18: the blended CoC made a moving half-blurred
band) - reverted. TAA after the depth of field (PurrRenderFeatures.taaBeforeDepthOfFieldEnabled = false): quarry stool
2.43 -> 2.14, Bistro Vespa 4.77 -> 4.99 (the bokeh of the street's highlights) - a trade-off, the default stays.
Pitfalls: a test's "no DoF" variant left the quarry profile's depth of field Off in memory (every later capture had no
DoF; tools/dof_restore.cs); qab.py variants that change PurrRenderFeatures.Current outlive the run (giHalfResolution was
left on). 17.4.29.
U32 (17.4.37) - the shimmer fixed on the result instead of the CoC: kernel Stabilize (after TAA only) blends the depth of
field's output with its own history (motion vectors, 3x3 clamp of this frame's output) where the 3x3 CoC exceeds 0.5 px.
Stool 2.46 -> 1.47, Vespa 4.75 -> 4.63; +0.17 ms 1080p. PurrRenderFeatures.depthOfFieldStabilization (0.85; 0: off).

## U25 - PURR GI's cost in the opaque pass (2026-10-17, the user: "features should be cheap")

Same pose, quarry descent, 1080p GPU (UNaniteUnity tools/gi_cost_qab.py): stock URP 13.1, PURR GI off 13.3 (the other PURR
features cost what URP's counterparts do), PURR GI 20.0 - update 1.8, the opaque pass 6.9 vs 2.5 without GI. Debug view
(PurrGIScreenPass.debugMatch, tools/gi_match.cmd): the half-resolution resolve stands for nearly every visible pixel, yet
it saved only 0.5 ms - the waves with one mismatching fragment (silhouettes of thousands of rocks) ran the full per-pixel
lookup. PurrGIScreen now falls back to the closest-in-depth resolved neighbour (relaxed: 10 % depth, same hemisphere),
the reflection too. The probes' rough reflections still cost ~2.1 ms with every visible pixel resolved (cause not found
without a shader profiler) and change nothing visible outdoors (tools/gi_refl_ab.cmd): volume parameter Probe Reflections.
Results: quarry frame 20.0 -> 19.4 (fallback) -> 16.6 ms (+ probe reflections off), opaque pass 6.94 -> 3.42 (+0.29
resolve); Bistro opaque 4.17 -> 1.76 (+0.13; stock URP 3.73). GI Half Resolution default on (also set in UNaniteUnity's
URP global settings). 17.4.30.

## U26 - the probe reflections' 2 ms: HLSL evaluates every operand (2026-10-17, the user: "find it, with a profiler or your own")

Nsight Graphics 2026.3.1 (extracted without admin, C:/Users/asdk/Tools/NsightGraphics) injects into the editor
(`ngfx --activity "GPU Trace Profiler" --exe Unity.exe ...`, .bluegent/ngfx_unity.cmd in UNanite), but GPU Trace stops
at "GPU Performance Counters unavailable": the driver keeps them for admins (NVIDIA Control Panel > Developer > Manage
GPU Performance Counters, or RmProfilingAdminOnly = 0 - needs the user's admin rights). Own profiler instead
(tools/gi_prof_mask.py): a global mask read by PurrGIApply skips parts at run time - same compiled shader, so registers
and occupancy stay, only the executed work changes - GPU pass times per mask, interleaved repeats (tools/qab_median.py).
Skipping the whole reflection block saved 0.83 ms, skipping its per-pixel lookup nothing although every pixel had the
resolve's reflection: `screenReflectionValid || PurrGIIrradiance(...)` - HLSL's || does not short-circuit, the full probe
lookup ran for every pixel. Nested ifs: opaque pass 6.30 -> 4.27 ms (old behaviour behind a mask bit, same session).
Audit of PURR + VGeo for the pattern (&& / || / ?: with an expensive operand): fixed the GI resolve's screen probe
occlusion lookup (0.82 -> 0.55 ms), GI / reflection hit shading, local light shadow rays, DoF slight gather, VGeo soft
sun shadow, culling (HZB, triangles, HLOD records), LOD crossfade. VGeo A/B (tools/swap_ab.py: HEAD vs working tree,
back to back): small (-0.1 ms shadows, -0.2 culling). Left: VgCull InstanceScale ?: (density LOD), VgVsm dirty ||
loop, PurrGIUpdate PurrGIOrder ?:, HDRP-only VgTerrainLitData. Note: the GPU ran at ~900-1600 MHz of 2115 this session
(absolute times ~1.4x 17.4.30's). 17.4.31.

## U38 - PURR Subsurface Scattering (2026-10-18, the user: "port them all: SSS, planar reflection probes, contact shadows, hair / fabric - SSS first")

HDRP's screen-space subsurface scattering on URP for PURR/Lit:
* Material: HDRP Lit's _MaterialID (0 Subsurface Scattering, 1 Standard), _DiffusionProfileHash / _DiffusionProfileAsset
  (GUID as 4 floats, as HDRP), _SubsurfaceMask (+ _SubsurfaceMaskMap, keyword _SUBSURFACE_MASK_MAP). PurrLitShaderGUI
  enables the pass PurrSubsurface for opaque SSS materials with a profile.
* PurrDiffusionProfile (ScriptableObject): HDRP's profile maths (shape S = 1 / D, filter radius at 99.7 % of the CDF),
  hash = random 23-bit mantissa with exponent 1 (a safe float). Volume PURR/Subsurface Scattering lists up to 15.
* Pass PurrSubsurface (ZTest Equal over the forward depth, fewer variants: no lightmaps, debug, probe options): the
  lighting library's static purrSplitDiffuse (PURR_SPLIT_DIFFUSE) adds up brdfData.diffuse x irradiance in
  LightingPhysicallyBased, GlobalIllumination and vertex lighting; MRT irradiance / post-albedo (RGBA16F, blue tagged as
  HDRP's TagLightingForSSS, alpha = mask) + sqrt(post-albedo), profile index (RGBA8).
* PurrSubsurfaceScattering.compute (8 x 8, group early-out): HDRP's EvaluateSss without the LDS cache and border
  attenuation. Compute shaders do not see global vector arrays - the profiles are set on the compute too.
* Composite: the new colour written at SSS pixels (Blend Off) - adding a signed change clamped its negative half away on
  the B10G11R11 camera colour (the blur only brightened).
* Check: debug view 3 (PurrSubsurfaceScatteringPass.debugView) removes the diffuse part: the SSS objects keep only their
  highlights - the split matches the forward lighting.
Cost 1080p (statue close-up, budget 40): 0.14 + 0.29 + 0.03 ms. Next: transmission (HDRP's thin / thick object modes,
Translucent material type), then planar reflection probes, contact shadows (PurrContactShadows exists - check against
HDRP), hair / fabric.

## U39 - SSS transmission, PURR Planar Reflection Probe (2026-10-18, the user: "finish SSS and do planar reflection probes, a couple of features at once")

Transmission: HDRP's thin / thick object modes and Material Type Translucent for PURR/Lit (see the 17.4.44 changelog).
Test SssTest.Run(..., backlit: true): the leaf (Translucent, thin) glows green against the low sun, the skin sphere red.
Found: thin mode with the pixel's screen-space shadow = no transmission (the leaf shadows itself; PURR's resolve offsets
along the geometric normal, away from the light) -> the shadow looked up 5 cm towards the light in URP's cascades.
PITFALL: force-reimporting core HLSL (Lighting.hlsl, GlobalIllumination.hlsl) in the running editor recompiles every
dependent shader live - twice the GPU hung (fence 258, editor lost); after editing the shader library restart the editor.
Planar reflection probes: HDRP's capture flow (probe camera before the viewer in the pipeline's camera loop - never a
camera inside another camera's rendering), ProbeSettingsUtilities' mirror matrix and oblique near plane, the influence box
as the proxy for the lookup, a 13-tap pyramid instead of box mips (a highlight stayed a square on a rough floor). +1.1 ms.
Next from the list: contact shadows (PurrContactShadows exists - compare with HDRP), hair / fabric.

## U40 - contact shadows for point and spot lights (2026-10-18, the list: "contact shadows - compare with HDRP")

Comparison: PURR Contact Shadows (U-earlier) = HDRP's directional contact shadows, resolved in PURR Sun Shadows. Gap: HDRP's
punctual lights (its DeferredContactShadow loops the tile's lights and stores a 24-bit mask + fade). Port: see the 17.4.45
changelog. Per-light result in the demo: the warm lamp's contact shadow shows the spot's blue light inside it and vice
versa. 0.16 ms per light at 1080p. Next from the list: hair / fabric shaders.

## U41 - fabric and hair (2026-10-18, the list's last item: "hair / fabric shaders")

HDRP's Fabric (cotton/wool, silk) and Hair (Kajiya-Kay) as PURR/Lit material types - see the 17.4.46 changelog. Found:
URP's InitializeInputData keeps inputData.tangentToWorld only with _NORMALMAP (silk and hair had a zero tangent: silk white,
hair without highlights). EDITOR CRASHES EXPLAINED: a scripted Camera.Render compiles every missing PURR/Lit variant
synchronously (~27 s each now - the forward fragment is ~167 KB of DXBC); after a shader-library change a new scene needs
many, the main thread blocks for minutes and Unity dies on a D3D12 fence timeout (no TDR, no Aftermath dump). Tools: build
the scene without rendering, tools/prewarm.cs (one render with asynchronous compilation), tools/shader_idle.py, then
render. The variant compile time (27 s vs ~11 s before the PURR feature ports) matters for player builds - a candidate
for trimming. List done: SSS, planar probes, contact shadows, hair / fabric.

## U42 - PURR/Lit compile time, Marschner hair (2026-10-18, the user: "Marschner and trim Lit so it builds faster")

Measured per keyword set (UNaniteUnity AgentScripts/CompileTiming.cs, run detached: the editor server caps synchronous
commands at 30 s; results in MediaWork/compile_timing.txt). Temporary feature keywords around the GI blocks showed PURR GI's
lookup = 95 % (without it the heavy Forward+ variant compiled in 1 s, 26 KB). Fix and numbers: 17.4.47 changelog. The
runtime A/B had to be interleaved in ONE session (tools/gi_ab_inline.py: swap the files, import, wait for asynchronous
compilation, measure in Play Mode) - two sessions differed by 25 % (the user's other editor shares the GPU). Remaining
heavy part: VGeo's sun provider lookup in non-screen-shadow variants (transparent, reflection cameras): 7.8 s.
Marschner: see the changelog.

## U43 - samples, Feature Guide, export (2026-10-18, the user: "samples importable from the Package Manager, a description window for every feature, one package to give to another user")

See the 17.4.48 changelog. Delivery: com.unity.render-pipelines.universal-17.4.48.tgz (Package Manager > + > Add package
from tarball, replacing URP) - the samples travel inside it; PURR_Samples.unitypackage as an extra.

## Log

* 2026-09-30: fork created (vendor commit `urp-upstream`), PURR/Lit + inspector + converter (U1), test project.
* 2026-09-30: U2 exposure in (Fixed / Automatic, lights x exposure / pi, GI and reflections x exposure, PURR/Skybox
  HDRI): sun 100 000 lux + the Bistro's sky at 20 000 lux render like the HDRP fork's daylight.
* 2026-09-30: U3 first look - the Bistro in the test project (193 HDRP Lit materials converted, the HDRP fork's tracked
  camera frames at their EV): geometry, materials and exposure match; shadows are lighter and orange-tinted (the sky's
  ambient probe unoccluded - it holds the HDRI's own Venetian houses at the horizon - and grazing sky reflections):
  PURR GI (U5) or baked APV next.
* 2026-09-30: U4 step 1 - VGeo moved in (folder `VGeo`): the HDRP fork's VGeo merged with the frozen UNanite repository's
  URP support (6 conflicts), builds without HDRP; `Hidden/VGeo/URP/PurrLitResolve` resolves PURR/Lit materials from
  the visibility buffer (URP Lit's passes with PurrLitInput.hlsl), PURR/Lit casts through the vertex-pulled shadow
  raster: procedural VGeo rocks render with PURR/Lit and URP/Lit, with shadows.
* 2026-09-30: U4 step 2 - the Bistro through VGeo on PURR (its 2482 renderers converted, PURR/Lit resolved from
  the visibility buffer): the HDRP fork's camera frames match the MeshRenderer version (shadow edges from VGeo's
  shadow raster). Next: PURR GI (U5), then VGeo's native hooks (sun clipmap as URP's main light shadow).
* 2026-09-30: U5 step 1 - PURR GI's world probes on URP (PurrRtScene, PurrRtLights, PurrGI.Probes, the volume
  component; compute shaders unchanged but the sky: the ambient probe packed for SampleSH9 and the reflection cubemap).
  The lookup is in URP's GlobalIllumination(): every URP Lit based shader and VGeo's resolve get it, forward and
  deferred; it replaces URP's SH / APV (not lightmaps) and the sky reflection (rough: the probes' radiance; smooth: the
  sharp reflection dimmed by the probes' sky occlusion). Test scene: bounce light, colour bleeding. Needs DX12 (batch
  mode: -force-d3d12). Next: the Bistro with PURR GI against the HDRP fork; the lookup per pixel at full resolution (the
  HDRP fork resolves at half resolution: cost to measure); screen probes; the café's lamps (CafeLook) in the test project.
* 2026-09-30: the Bistro on PURR with PURR GI (through VGeo, 64 frames per camera pose, the HDRP fork's EV): the
  orange cast and the lit shadows are gone - facades, awnings and the café's front close to the HDRP fork; the HDRP
  fork's shadows are still a little deeper in places (screen probes, HBAO / contact shadows not ported yet).
* 2026-09-30: the fork gets its own name - **PURR, Proper Universal-Resolution Render** (folders, types, shaders, menus,
  globals; `.meta` GUIDs kept: materials and profiles keep their references); the test project is `PURRTest`.
* 2026-09-30: U5a steps 1-3 - PURR Sun Shadows, VGeo's sun clipmap on URP as the provider, PURR Contact Shadows: the
  Bistro's clipmap has 5 levels of 8192 (4 mm .. 6 cm texels); contact-hardening penumbrae and the chairs' shadows as
  in the HDRP fork. The shaded areas are still brighter than the HDRP fork's (HBAO, screen probes: next).
* 2026-09-30: UNaniteUnity (the main project) moves to PURR on its branch `purr`: URP from the registry and the HDRP
  fork replaced by this package (`file:../../PURR`); HDRP-only content (the Enemies demo's code, the quarry sample)
  excluded from compilation until ported.
* 2026-09-30: U5a step 4 - PURR HBAO. Like-for-like stills (the HDRP fork's grading and vignette in PURR's volume): the
  remaining gap is a general +0.45 EV (sunlight too), not the shadows - TODO (calibration).
* 2026-09-30: U6 - the café on PURR. PURR Cinematic depth of field (the HDRP fork's PHRR Cinematic: the Depth Of Field
  override's mode, lens from the physical camera); the quarry sample's camera rig and the café's tools (CafeLook,
  CafeCineDirector) run on PURR in UNaniteUnity; PURR Sun Shadows for transparent surfaces and reflection-probe cameras
  (the provider's clipmap in URP's MainLightShadow where the cascades are used: glasses glowed with sunlight through the
  roof); Project Settings > Quality > PURR; fixes: post-processing never ran (renderer without post-process resources),
  PURR GI's volume stack after a pipeline re-creation, VGeo icons, Shader Graphs imported empty.
* 2026-09-30: U7 - PURR Reflections (screen trace + inline ray tracing, glass: frontmost transparent receiver, depth of
  field sees it) and PURR Anti-Flicker (specular AA, firefly filter). The café side by side with the HDRP fork: the
  Vespa's chrome reflects the street, the glasses reflect the room and the windows and stay sharp in focus, the photo-flash
  glints are gone. 1080p RTX 3060: streets 39 / Vespa 36 / fly-in 40 / rack 42 fps (without reflections 44 / 41 / 45 /
  47: +1.5 ms GPU); the HDRP fork's 92 / 89 / 80 / 75 - the lamps' shadows (~13 ms, no cache) stay the main gap.
* 2026-09-30: U8 - PURR Sky (the skybox captured and GGX-convolved: PURR GI's sky was the stale baked default reflection -
  the street's shade dark orange, now blue-grey like the path tracer's), contact shadows as the light's opt-in (HDRP),
  the café's interior lifted 0.24 m onto the door's threshold.
* 2026-09-30: U9 - PURR shadow cache: still lamps keep their shadow maps in a per-camera atlas where every light keeps its
  place; the café 59 / 52 / 62 / 64 fps (was 40 / 37 / 42 / 43).
* 2026-09-30: U10 - PURR TAA (HDRP's temporal antialiasing on URP: anti-flicker, history sharpening, speed rejection);
  2-3 x fewer sparkles than URP's TAA in the café's clips; STP at 100 % measured (sharper, sparkles more).
* 2026-09-30: U11 - PURR Fog (HDRP's fog without volumetrics); the café's street haze as on the HDRP fork; the sunlit
  street now matches the HDRP fork's frame, the shade is 0.5 EV darker (GI).
* 2026-09-30: U12 - depth priming (the opaque pass shaded overdraw with PURR GI: 7 ms), PURR GI at half resolution (off
  by default), PurrGI.BindLookup (compute kernels read the lookup's arrays as zeros: PURR Reflections' hits had no GI);
  the café 70 / 72 / 69 / 71 fps.
* 2026-09-30: U13 - fog on transparents and in density between volumes, specular AA of the reflections' smoothness, Light
  Radius Specular, GI decorrelated rays, PURR/Skybox Physical, VGeo terrain resolve on URP (the desert), PURR Skinning
  (compute, compact format); videos PURR_Cafe_v4 and PURR_Desert.
* 2026-10-01: U14 - back face shadowing, sun contact shadows (kerbs, cornices), horizon occlusion, TAA before depth of field,
  the physical sky attenuates the sun (the desert's colour as HDRP's), PURR Skinning batched and measured, component icons,
  stock URP switch; video PURR_Quarry_2x2.
* 2026-10-16: U15 - PURR Volumetric Clouds (HDRP's cloud model and lighting, own trace / temporal / composite passes),
  package version 17.4.16 (PURR 0.16), author in package.json.
* 2026-10-16: U15 step 2 - the clouds' shadow on the ground (17.4.17).
* 2026-10-16: U15 step 3 - the clouds in PURR Sky's reflection cubemap (17.4.18).
* 2026-10-16: U15 step 4 - perceptual blending, GPU cost measured (17.4.19).
* 2026-10-16: U16 - URP decals checked on PURR/Lit and VGeo, VGeo terrain resolve receives decals (17.4.20).
* 2026-10-16: U17 - PURR Reflections in deferred (17.4.21).
* 2026-10-16: U18 - PURR Volumetric Fog (17.4.22).
* 2026-10-16: U18 step 2 - point and spot lights in the volumetric fog (17.4.23).
* 2026-10-16: U19 - PURR Ray-Traced Shadows (17.4.24).
* 2026-10-16: U20 - PURR Ray-Traced Ambient Occlusion (17.4.25).
* 2026-10-16: U21 - shadow rays through VGeo's proxies (17.4.26).
* 2026-10-16: U22 - half resolution RT shadows and RTAO (17.4.27).
* 2026-10-17: U23 - PURR GI Screen Probes; RT proxy culling hang fixed (17.4.28).
* 2026-10-17: U24 - penumbra-aware RT shadow filter; DoF contour shimmer analysed (17.4.29).
* 2026-10-17: U25 - PURR GI cheaper in the opaque pass: resolve fallback, Probe Reflections switch (17.4.30).
* 2026-10-17: U26 - non-short-circuit && / || / ?: with expensive operands fixed in PURR + VGeo; opaque pass -2 ms (17.4.31).
* 2026-10-17: U27 - Nsight GPU Trace tooling; sun shadow pass: adaptive disk taps, cascades only where needed (17.4.32).
* 2026-10-18: U28 - lost D3D12 device on scene / Play Mode switches: exposure groupshared OOB, RT scene meshes kept with retired structures, buffer OOB reads (17.4.33).
* 2026-10-18: U29 - lamp shadows in PURR Volumetric Fog (URP's additional light shadow atlas; +0.1 ms for 4 lights) (17.4.34).
* 2026-10-18: U30 - VGeo's sun clipmap and the clouds' shadow in PURR Volumetric Fog (+0.05 ms) (17.4.35).
* 2026-10-18: U31 - PURR Local Volumetric Fog boxes (+0.01 ms per box) (17.4.36).
* 2026-10-18: U32 - depth of field contour shimmer: the result's own history after TAA (-40 % flicker, +0.17 ms) (17.4.37).
* 2026-10-18: U33 - FrameGen (AMD FSR 3.1 frame generation) merged into PURR with URP inputs; quarry player x2.00 shown frames (17.4.38).
* 2026-10-18: U34 - the Bistro stills' dark edge outlines = PURR TAA history of another pose in same-frame renders (tools); TAA resets on a moved re-render (17.4.39).
* 2026-10-18: U35 - DoF stabilization stronger for still pixels (still camera shimmer 1.29 -> 0.95, no ghosts in motion) (17.4.40).
* 2026-10-18: U36 - local volumetric fog density masks (3D texture, tiling, scroll; 64^3 atlas of 8 slots; ~free) (17.4.41).
* 2026-10-18: U37 - volumetric fog XY filter (HDRP's Gaussian, geometry-aware, separable; +0.14 ms) (17.4.42).
* 2026-10-18: U38 - PURR Subsurface Scattering (HDRP's Burley screen-space SSS for PURR/Lit; diffusion profiles in a volume; ~0.45 ms close-up 1080p) (17.4.43).
* 2026-10-18: U39 - SSS transmission (thin / thick, Translucent) and PURR Planar Reflection Probe (mirrored capture, filtered mips; +1.1 ms) (17.4.44).
* 2026-10-18: U40 - contact shadows of point / spot lights (up to 24, HDRP's punctual contact shadows; 0.16 ms per light) (17.4.45).
* 2026-10-18: U41 - fabric (cotton/wool, silk) and hair (Kajiya-Kay) material types for PURR/Lit (17.4.46).
* 2026-10-18: U42 - PURR/Lit forward variants compile 3-5x faster (one PURR GI lookup site; GPU unchanged); Marschner hair (17.4.47).
* 2026-10-18: U43 - Package Manager samples for 7 features, Window > PURR > Feature Guide, tarball export (17.4.48).
* 2026-10-19: U44 - PURR Water (HDRP's FFT water High, Gerstner Mobile, SSPR reflections, caustics, foam; +1.4 / +0.27 ms 1080p), PURR Underwater, PURR Water Drops, PURR Ray Tracing switch and status in the Graphics settings, FrameGen in English (17.4.49).
* 2026-10-19: U45 - icons for the water, underwater, drops, clouds, local fog, planar probe, RT, SSS components; the package as .unitypackage too (17.4.50).
* 2026-12-26: U51 - VGeo occlusion culling complete on URP: hidden clusters are not drawn (dense street 163 -> 369 FPS, open field unchanged; RTX 3060 1080p), video and page VGeo/Documentation~/OcclusionCulling.md (17.6.57).
