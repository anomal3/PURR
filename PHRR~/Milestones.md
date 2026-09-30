# PHRR on URP — milestones

PHRR (*proper high-resolution render*) on the Universal Render Pipeline: a fork of URP 17.4.0 that becomes the main
line of PHRR. Unity develops URP and no longer adds features to HDRP, so PHRR's HDRP fork (`anomal3/PHRR`, the HDRP
17.4.0 fork with VGeo inside) is the source the features are copied from, and this package is where they live from now
on. It keeps the URP package id `com.unity.render-pipelines.universal`, so URP content (pipeline and renderer assets,
renderer features, Shader Graph's URP target, VFX Graph, URP materials) keeps working unchanged.

**Base**: URP 17.4.0 as published in the Unity registry (Documentation~ and Samples~ left out) - the first commit,
also on the branch `urp-upstream`. A newer URP goes onto `urp-upstream` as a new vendor commit and the PHRR commits are
rebased onto it. PHRR's changes stay small edits in URP's files (marked `// PHRR:`) plus PHRR's own files in `PHRR`
folders (`Shaders/PHRR`, `Editor/PHRR`, `Runtime/PHRR`), so the rebases stay easy.

**Licensing**: URP's code and our changes to it stay under the Unity Companion License (`LICENSE.md`). VGeo, when it
moves in (folder `VGeo`), keeps its own license as in the HDRP fork (GPL-3.0 with a Unity exception, `VGeo/NOTICE.md`),
never mixed with URP's code in one file.

**Rules** (as in the HDRP fork): plan and risks here before coding; measure (Play Mode, 1080p / 1440p / 4K, GPU pass
profile); image tests against the HDRP fork and against a path-traced reference where it applies; local commits by
Roman without co-authors; no code from Unreal Engine (public talks and papers only).

**Test project**: `D:/UnityGithub/PHRRUrpTest` (Unity 6000.4.4f1, `Packages/manifest.json` ->
`"com.unity.render-pipelines.universal": "file:../../PHRR-URP"`), `Assets/Editor/PhrrUrpSetup.cs` (batch mode:
URP asset, PHRR/Lit test scene, shader report, render to PNG).

## U0 — fork and baseline

1. This repository: URP 17.4.0 vendor commit, the package's display name and description, this plan. (done)
2. The test project renders with the fork (Forward+ and Deferred+), no errors. (done: see the log below)

## U1 — PHRR/Lit, the HDRP-style main shader

The user's main requirement: next to URP's own shaders, a second main lit shader like HDRP's Lit - Base Map, Normal
Map, Mask Map - so HDRP content comes over as it is.

* `Shaders/PHRR/PhrrLit.shader`, `PhrrLitInput.hlsl`, `PhrrLitPasses.hlsl`: HDRP Lit's material on URP Lit's passes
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
  `_DOUBLESIDED_ON`, `_SURFACE_TYPE_TRANSPARENT`), derived from the properties by `PhrrLitShaderGUI.SetupMaterial`.
* `Editor/PHRR/PhrrLitShaderGUI.cs`: HDRP-like inspector (Surface Options, Surface Inputs, Detail Inputs, Emission
  Inputs, Advanced Options). `Editor/PHRR/PhrrMaterialConverter.cs`: Tools > PHRR > Convert Materials to PHRR Lit -
  HDRP Lit materials (also with HDRP missing from the project: the material file still names HDRP Lit's shader and
  keeps its properties) switch over as they are, URP Lit materials get their properties renamed.
* Not in PHRR/Lit yet (HDRP Lit has them): UV1-3 / planar / triplanar mapping, height map (parallax, tessellation),
  bent normals, object-space normals, material types (subsurface scattering, translucency, anisotropy, iridescence,
  specular color), coat mask, specular occlusion modes, refraction, geometric specular AA.

## U2 — physical light units and exposure (next)

HDRP content is lit in physical units (the sun 100 000 lux, lamps in lumens / candela, emission in nits) and seen
through a camera exposure (EV100, fixed or automatic). URP has no exposure: its lights are in "display" units. PHRR
brings HDRP's model over:

* a `PHRR Exposure` volume component (Fixed EV100, Automatic histogram with limits, compensation, adaptation speeds,
  metering mask) - HDRP's exposure compute shaders copied (`Runtime/PHRR/Exposure`).
* pre-exposure as HDRP does it: the camera's exposure multiplier scales the lights' colors when URP uploads them
  (main light, additional lights incl. Forward+ and Deferred+ light buffers), the ambient probe / APV / lightmaps and
  reflection probes in the GI functions (`ShaderLibrary/GlobalIllumination.hlsl`), the sky shader; emission by
  `_EmissiveExposureWeight` (already in PHRR/Lit: `_PhrrExposureParams`). Unlit / UI / particles stay at display
  brightness as in URP.
* automatic exposure reads back 1-2 frames late for the CPU side (the lights) - the adaptation is slow, as HDRP's.
* risk: URP's color buffer is B10G11R11 by default: the sun on a smooth surface (100 000 lux x a sharp GGX lobe) must
  never be written unexposed - hence pre-exposure, never post-exposure.

## U3 — the Bistro on PHRR-URP

The café scene of the HDRP fork (UNaniteUnity `Assets/UNaniteTest/Bistro`) in the test project: its HDRP Lit
materials through the converter, the lights with their physical intensities (U2), a PHRR sky (HDRI in nits), the same
camera path - side by side with the HDRP fork's café video.

## U4 — VGeo in PHRR-URP

VGeo already renders under URP (the frozen UNanite repository's 0.15.0: RenderGraph passes next to URP's). It moves
into this package (folder `VGeo`, as in the HDRP fork) with the HDRP fork's later work merged, then the native hooks:
VGeo's visibility buffer resolved into URP's GBuffer (Deferred+) and its depth into URP's depth, VGeo's sun clipmap as
URP's main light shadow, VGeo's GI proxies for the ray-traced GI (U5).

## U5 — PHRR's lighting features

In the order of their weight in the HDRP fork's look, each against the path-traced reference where it applies:
sun clipmap shadows (cached pages, disk filter), PHRR GI (world probes, inline ray tracing, lamps in GI; screen probes),
HBAO / contact shadows, PHRR depth of field, volumetric fog and haze, screen-space reflections / glass, PHRR's
anti-flicker (probe hysteresis, TAA settings). HDRP features URP already has keep URP's version (SSAO, decals, bloom,
tonemapping, APV, motion blur) unless the HDRP fork's look needs more.

## Log

* 2026-09-30: fork created (vendor commit `urp-upstream`), PHRR/Lit + inspector + converter (U1), test project.
* 2026-09-30: U2 exposure in (Fixed / Automatic, lights x exposure / pi, GI and reflections x exposure, PHRR/Skybox
  HDRI): sun 100 000 lux + the Bistro's sky at 20 000 lux render like the HDRP fork's daylight.
* 2026-09-30: U3 first look - the Bistro in the test project (193 HDRP Lit materials converted, the HDRP fork's tracked
  camera frames at their EV): geometry, materials and exposure match; shadows are lighter and orange-tinted (the sky's
  ambient probe unoccluded - it holds the HDRI's own Venetian houses at the horizon - and grazing sky reflections):
  PHRR GI (U5) or baked APV next.
* 2026-09-30: U4 step 1 - VGeo moved in (folder `VGeo`): the HDRP fork's VGeo merged with the frozen UNanite repository's
  URP support (6 conflicts), builds without HDRP; `Hidden/VGeo/URP/PhrrLitResolve` resolves PHRR/Lit materials from
  the visibility buffer (URP Lit's passes with PhrrLitInput.hlsl), PHRR/Lit casts through the vertex-pulled shadow
  raster: procedural VGeo rocks render with PHRR/Lit and URP/Lit, with shadows.
* 2026-09-30: U4 step 2 - the Bistro through VGeo on PHRR-URP (its 2482 renderers converted, PHRR/Lit resolved from
  the visibility buffer): the HDRP fork's camera frames match the MeshRenderer version (shadow edges from VGeo's
  shadow raster). Next: PHRR GI (U5), then VGeo's native hooks (sun clipmap as URP's main light shadow).
* 2026-09-30: U5 step 1 - PHRR GI's world probes on URP (PhrrRtScene, PhrrRtLights, PhrrGI.Probes, the volume
  component; compute shaders unchanged but the sky: the ambient probe packed for SampleSH9 and the reflection cubemap).
  The lookup is in URP's GlobalIllumination(): every URP Lit based shader and VGeo's resolve get it, forward and
  deferred; it replaces URP's SH / APV (not lightmaps) and the sky reflection (rough: the probes' radiance; smooth: the
  sharp reflection dimmed by the probes' sky occlusion). Test scene: bounce light, colour bleeding. Needs DX12 (batch
  mode: -force-d3d12). Next: the Bistro with PHRR GI against the HDRP fork; the lookup per pixel at full resolution (the
  HDRP fork resolves at half resolution: cost to measure); screen probes; the café's lamps (CafeLook) in the test project.
* 2026-09-30: the Bistro on PHRR-URP with PHRR GI (through VGeo, 64 frames per camera pose, the HDRP fork's EV): the
  orange cast and the lit shadows are gone - facades, awnings and the café's front close to the HDRP fork; the HDRP
  fork's shadows are still a little deeper in places (screen probes, HBAO / contact shadows not ported yet).
