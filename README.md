<div align="center">

# PURR

**Proper Universal-Resolution Render**

Unity's Universal Render Pipeline with what it lacks: HDRP-style water, clouds and fog, ray tracing,<br>
virtual geometry, DLSS / FSR upscaling and frame generation. Free, for any Unity project.

[![Release](https://img.shields.io/badge/release-0.58%20(17.6.58)-2ea44f)](https://github.com/anomal3/PURR/releases/latest)
![Unity](https://img.shields.io/badge/Unity-6000.6-black?logo=unity)
![URP](https://img.shields.io/badge/based%20on-URP%2017.6-blue)
![License](https://img.shields.io/badge/license-free-brightgreen)
[![Discord](https://img.shields.io/badge/Discord-questions%20%26%20help-5865F2?logo=discord&logoColor=white)](https://discord.gg/VcmZjXuPRb)

[**Download**](https://github.com/anomal3/PURR/releases/latest) · [Install](#install) · [Features](#features) · [Numbers](#numbers) · [Good to know](#good-to-know) · [Support](#support-the-project)

</div>

<img src=".github/media/street_vespa.jpg" alt="A blue scooter on a sunny street, rendered in Unity with PURR">

<p align="center"><sub>Unity with PURR. This shot runs in real time at about 70 FPS on an RTX 3060 at 1920 × 1080.</sub></p>

## What is it

Unity no longer adds features to HDRP, and URP never had many of them. PURR is a fork of URP 17.6 that closes this gap:
HDRP's features are ported to it, and new ones are written from scratch.

- **It replaces URP and stays compatible with it.** The package id is the same, so your URP assets, renderer features and
  Shader Graphs keep working.
- **You pay only for what you turn on.** Every big feature is a switch, and its price in milliseconds is listed.
- **Coming from HDRP?** Lit materials switch over with one menu command: PURR/Lit has the same maps and property names.

## Video: a walk to the café

[![A walk along a street to a café and a blue scooter](.github/media/cafe.webp)](https://github.com/anomal3/PURR/releases/download/v17.6.58/PURR_Cafe_2K.mp4)

A street and a café with ray-traced bounced light and reflections, haze, lamps with shadows and depth of field.
[Full video, 2K, 57 s](https://github.com/anomal3/PURR/releases/download/v17.6.58/PURR_Cafe_2K.mp4)

## Video: geometry nobody sees is not drawn

[![Virtual geometry with occlusion culling off and on](VGeo/Documentation~/Media/occlusion.webp)](VGeo/Documentation~/Media/occlusion.mp4)

VGeo is PURR's virtual geometry, similar to Nanite in Unreal Engine. It cuts models into small clusters, picks the level of
detail on the GPU and skips every cluster that is hidden behind something else. The picture stays the same, pixel for pixel.

[How it works and how it was measured](VGeo/Documentation~/OcclusionCulling.md) · [full video, 26 s](VGeo/Documentation~/Media/occlusion.mp4)

## Screenshots

| | |
|---|---|
| ![Café on a corner of a paved street](.github/media/cafe_corner.jpg) | ![The scooter close up](.github/media/vespa_close.jpg) |
| **Street:** ray-traced bounced light, soft sun shadows, haze | **Close-up:** ray-traced reflections, depth of field |
| ![Inside the café](.github/media/cafe_interior.jpg) | ![Under water](.github/media/underwater.jpg) |
| **Café:** four shadowed lamps and the light they bounce around the room | **Under water:** caustics, floating objects, the surface from below |

**The same place and the same light: standard URP on the left, PURR on the right**

![Ruins in a desert: URP on the left, PURR on the right](.github/media/quarry_urp_vs_purr.jpg)

The numbers in the picture were taken in the editor, with VGeo on both sides. PURR draws more here, so it is slower than bare
URP; the [table below](#numbers) shows by how much.
[Full video, 72 s](https://github.com/anomal3/PURR/releases/download/v17.6.58/PURR_Quarry_URP_vs_PURR.mp4)

## Features

| | What you get |
|---|---|
| **Water** | Oceans, rivers and pools with FFT waves, foam, caustics and refraction; the underwater view, drops on the lens, wakes and ripples; a light version for mobile |
| **Sky and weather** | Volumetric clouds with shadows, a physical sky, height fog and volumetric fog with light shafts |
| **Ray tracing** | Global illumination, reflections, sun shadows and ambient occlusion, plus a path tracer for reference shots |
| **Virtual geometry** | VGeo: meshes and terrain with millions of triangles, automatic detail levels, occlusion culling, streaming, destruction |
| **Shadows** | Soft sun shadows that get sharper at the contact, contact shadows, HBAO, a cache for lamp shadows |
| **Materials** | PURR/Lit with HDRP's inputs: skin, leaves, fabric, hair, height maps, tessellation, heat haze |
| **More frames** | NVIDIA DLSS 4, AMD FSR 3.1 / 4, FSR 3.1 frame generation with NVIDIA Reflex and AMD Anti-Lag 2 |
| **Grass** | Grass over a whole terrain, generated on the GPU, moved by wind and pressed down by whatever walks through it |
| **Camera** | Physical light units and automatic exposure, cinematic depth of field, HDRP's TAA, a firefly filter |
| **For programmers** | Custom passes like in HDRP, hooks for your own shaders, water height for scripts |

The whole list, with the settings and the price of each feature, is in the editor: **Window > PURR > Feature Guide**.

## Numbers

All of them were measured on an **RTX 3060 at 1920 × 1080**.

**Virtual geometry, occlusion culling off and on**

| Scene | Off | On |
|---|---|---|
| Flight along a street | 163 FPS | **369 FPS** |
| The same street, still camera | 185 FPS | **416 FPS** |
| Open field, nothing is hidden | 115 FPS | 115 FPS |

The street is a test scene made for this. Expect less in a real game.

**What the effects cost**

| Effect | GPU time |
|---|---|
| Water, high quality / mobile | 1.4 ms / 0.27 ms |
| Volumetric clouds, half / quarter resolution | 0.51 ms / 0.25 ms |
| Height fog / volumetric fog | 0.07 ms / 0.25 ms |
| HBAO, street scene | 0.7 ms |
| Subsurface scattering, close-up | 0.46 ms |
| Contact shadows of two lamps | 0.31 ms |
| Planar mirror at half resolution | 1.1 ms |
| Ray-traced reflections, café scene | 1.5 ms |
| Ray-traced ambient occlusion, 2 rays, simple scene | 0.66 ms |

**Everything together**, average of a 72-second flight over a quarry of scanned rocks (PURR 0.31)

| | GPU time | FPS |
|---|---|---|
| URP: shadow maps, SSAO, TAA | 8.5 ms | 113 |
| PURR: ray-traced GI, reflections, clouds with shadows, volumetric fog, HBAO | 12.5 ms | 78 |
| The same plus ray-traced shadows and ambient occlusion | 13.6 ms | 73 |

**Frame generation**, quarry scene in a Windows build: 124 FPS without it; with it, 90 rendered and **180 shown**.

## Install

You need **Unity 6000.6**. Commit your project or make a copy of it first.

**From the release (recommended)**

1. Download `com.unity.render-pipelines.universal-17.6.58.tgz` from the
   [latest release](https://github.com/anomal3/PURR/releases/latest) and keep it in a permanent place, for example next to
   your project: Unity reads the package from that file.
2. In Unity open **Window > Package Manager > + > Install package from tarball** and pick the file. It takes the place of
   the standard URP.

**From git**

In the same menu choose **Install package from git URL** and paste:

```
https://github.com/anomal3/PURR.git#v17.6.58
```

**Then**

1. Open **Window > PURR > Feature Guide**. It describes every feature and can import its sample scene.
2. The switches are in **Project Settings > Graphics > URP > PURR**.
3. Ray tracing, DLSS and FSR need **Direct3D 12**. The same page has a button that switches the project to it.
4. DLSS and FSR: **Tools > PURR > Upscalers**, then pick the upscaler in the URP asset.
5. Materials from HDRP or URP Lit: **Tools > PURR > Convert Materials to PURR Lit**.
6. Virtual geometry: **Tools > VGeo > Scene Setup** shows what can be converted, and converts it.

To go back to the standard URP, remove the line `com.unity.render-pipelines.universal` from `Packages/manifest.json` and
install URP again. Materials on PURR's own shaders will need a URP shader.

## What it runs on

| | Needs |
|---|---|
| Editor | Unity 6000.6 on Windows |
| Ray tracing | Direct3D 12 or Vulkan, and an NVIDIA RTX, AMD RX 6000 or newer, or Intel Arc card |
| DLSS | Windows, Direct3D 12, NVIDIA RTX |
| FSR 3.1 / 4 | Windows, Direct3D 12. FSR 4 runs on the AMD cards that support it, the others get FSR 3.1 |
| Frame generation | Windows builds on Direct3D 12, any card with Shader Model 6.2. It does nothing in the editor |

## Good to know

- I am one developer, and I test on one card, an RTX 3060. If you run PURR on something else, please tell me how it went.
- Virtual geometry pays off with a lot of dense geometry: scans, cities, rocks. On my own game maps, which have light
  models with good LODs, ordinary meshes turned out to be 0.3 to 0.7 ms faster.
- PURR GI needs VGeo in large scenes. With thousands of ordinary meshes it can hang the GPU.
- DLSS, FSR and TAA need **Post Processing** to be on in the camera. Without it the picture is only stretched.
- VR and MSAA cameras have no occlusion culling, and some effects do not work in VR.
- The VK Play overlay conflicts with frame generation. If your game has an anti-cheat, test the two together first.

What changed: [CHANGELOG](CHANGELOG.md). What is planned: [TODO](PURR~/TODO.md).

## Support the project

I make PURR alone, in my free time. If it helped you and you would like to support it, you can send USDT:

**USDT, TRC-20 network:** `TYdALudExGBdgWYEqiZTZ6J6kyHf39U8pq`

<img src=".github/media/donate_usdt_qr.jpg" width="220" alt="QR code of the USDT TRC-20 address">

A star on the repository, a bug report or a screenshot of your game helps too. Questions and news:
[Discord "Unity - Another life"](https://discord.gg/VcmZjXuPRb).

## License

**PURR is free.** Take it, change it and use it in any Unity game or app, paid or not. You don't have to ask.

- **What I wrote myself** (VGeo, PURR Grass, PURR GI, the FSR and frame generation integration and more) is under
  [MIT No Attribution](LICENSE.md): do what you want with it. If you leave a link to this repository in your credits, I will
  be grateful, but it is not required.
- **What comes from Unity** (URP itself and the parts ported from HDRP) stays under the
  [Unity Companion License](http://www.unity3d.com/legal/licenses/Unity_Companion_License). It is free too, but only for use
  with Unity. I can't change this part.
- **Libraries of others** (AMD FidelityFX, AMD Anti-Lag 2, NVIDIA NVAPI, meshoptimizer) are under MIT. Notices:
  [frame generation and FSR](FrameGen/Third%20Party%20Notices.md), [VGeo](VGeo/NOTICE.md), [URP](Third%20Party%20Notices.md).

## Credits

- URP and HDRP: Unity Technologies.
- Street and café: Amazon Lumberyard, *Amazon Lumberyard Bistro*, Open Research Content Archive (ORCA), July 2017,
  [CC-BY 4.0](https://creativecommons.org/licenses/by/4.0/). Rocks and ruins: Quixel Megascans.
- PURR: Roman Koscheev ([anomal3](https://github.com/anomal3)). VGeo was called UNanite before; its last standalone version
  and demo are in [UNanite-Demo](https://github.com/anomal3/UNanite-Demo).
