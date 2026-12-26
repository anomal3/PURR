# Occlusion culling: geometry nobody sees is not drawn

![Occlusion culling off and on: the same picture, 163 and 369 FPS; seen from above, what is drawn](Media/occlusion.webp)

Full video: [Media/occlusion.mp4](Media/occlusion.mp4).

## What it is

VGeo cuts every model into clusters of about 100 triangles. Before a frame is drawn, a compute shader checks each of them
against the depth of the scene and drops the ones that are completely behind something else: the rooms behind a facade, the
street behind the next block, the back half of a rock pile. Their triangles are never drawn.

This is the principle of Nanite in Unreal Engine ("two-pass occlusion culling"), written from scratch for URP from public
talks and papers. It works on parts of a model: a house whose corner shows draws only the clusters of that corner. Culling of
whole objects (Unity's own GPU occlusion culling) has to draw all of it.

## What it is for

Scenes with depth: cities, interiors, ruins, canyons, dense forests - wherever a lot of detailed geometry stands behind other
geometry. The image does not change; the tests compare it pixel by pixel with culling off.

It does not help in open views, where little is hidden: an open field, a camera high above the terrain. The check has a fixed
price of its own, so such views switch it off by themselves and only try again now and then.

## Results

| RTX 3060, 1920 x 1080 | off | on | |
|---|---|---|---|
| Flight along a street, 300 camera positions | 163 FPS (6.12 ms) | **369 FPS** (2.71 ms) | +126 % |
| Still view of the street | 185 FPS (5.40 ms) | **416 FPS** (2.41 ms) | +124 % |
| The same, the houses are regular MeshRenderers | 227 FPS (4.40 ms) | **681 FPS** (1.47 ms) | +200 % |
| Open field, nothing hidden: the worst case | 115 FPS (8.69 ms) | 115 FPS (8.71 ms) | 0 % |

On the street it draws 7 000 clusters (0.75 million triangles) instead of 75 000 (8 million). Not one pixel differs in the 300
frames of the flight.

The fixed price is about 0.16 ms per frame; the open field pays it only until the automatic throttle has noticed that there is
nothing to gain. It pays for itself from roughly 4 000 hidden clusters on.

The scene is made for this: nearly everything stands behind the houses. **In a game expect less** - it depends on how much of the
frame's time VGeo takes and how much of its geometry is hidden.

How it was measured: a synthetic town, 4 865 instances of houses (about 300 000 triangles each) and rocks; the field: 22 617
rocks. Forward+ with depth priming, pixel error 1, hybrid direct raster, no shadows, no post-processing; Unity 6000.6 editor without a
window, Direct3D 12. FPS come from the time between frames with the GPU as the bottleneck; medians of 8 blocks of 40 frames per
configuration (flight: 9 flights), configurations taking turns. The video was captured in a separate run.

## How it works

1. **Start from the last frame.** Every instance, then every node of its cluster tree, then every cluster is tested against a
   depth pyramid of the previous frame. What was visible is drawn right away, what was hidden goes on a list.
2. **Check again.** A second depth pyramid is built from what this frame has drawn so far, and the listed items are tested
   against it. Whatever came into view - the camera turned, a door opened - is drawn in the same frame. That is why nothing
   pops in and nothing is missing.
3. **Remember.** The finished depth becomes the pyramid of the next frame.

Everything runs on the GPU; the CPU neither waits for the results nor knows how many clusters are left. When nothing was hidden,
the second step costs next to nothing (empty indirect dispatches).

What hides geometry: VGeo's own geometry, and regular opaque MeshRenderers and terrain. What can be hidden: VGeo's geometry
(`VirtualGeometryRenderer`, `VirtualGeometryTerrain`). Regular MeshRenderers are not culled by it.

## Using it

It is on by default. The settings are in the VGeo settings asset, section *Occlusion culling (M4)*:

| Setting | Meaning |
|---|---|
| Occlusion Culling | the feature itself |
| Occlusion Expanded | also for materials the visibility buffer does not draw: alpha-tested, transparent, Simple Lit |
| Occlusion Auto Throttle | switch it off in views where it hides too little |
| Occlusion Min Hidden Clusters | how many hidden clusters are enough to keep it on |
| Occlusion From Mesh Renderers, Occluder Layers | which regular objects hide geometry; leave out layers of small props |
| Occluder Alpha Tested | foliage and fences hide geometry too (rarely worth it) |

**Materials.** PURR/Lit and URP's Lit, Complex Lit, Simple Lit, Baked Lit and Unlit are known to be safe. A Shader Graph or custom
shader may move its vertices or ignore the depth, which a material does not tell, so these are drawn as before until you say
otherwise. For a shader without vertex animation and with the usual depth test:

```csharp
material.SetOverrideTag("VGeoOccludable", "True");  // "False" exempts a material of a known shader
VgWorld.RefreshMaterial(material);                   // in a player, after the change
```

**Seeing it.** Turn on *Freeze Culling* in the settings and move the camera: what was culled is missing from where you look now.
The Scene View overlay *VGeo* shows how many clusters are hidden.

## Limits

* No occlusion culling for cameras with MSAA, for XR, overlay cameras, dynamic resolution and cameras that render straight to
  the back buffer (they draw as before).
* Shadow maps on URP are not culled by occlusion.
* In the frame after a sudden camera cut a few pixels (below 0.1 %) can differ slightly in shading, because recovered clusters
  of large triangles are shaded by the visibility buffer instead of the material's own pass. Nothing is missing.
* A regular renderer whose shader has a `DepthOnly` pass but does not write depth in its opaque pass, or uses `ZTest Less`,
  must be kept off *Occluder Layers*: its depth is drawn early.

Implementation: *Occlusion (M4)* and *Occlusion on URP* in [Architecture.md](Architecture.md).
