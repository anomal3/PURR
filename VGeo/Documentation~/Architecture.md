# VGeo — Architecture (M0)

Virtualized geometry for Unity 6 (6000.2+). Primary target HDRP 17.x (deferred + forward),
secondary URP 17.x. D3D12 first, Vulkan second. Rendering cost scales with pixels, not with
source triangles.

Status of this document: **M0 design, validated against HDRP 17.4.0 / Unity 6000.4.4f1 sources.**
Sections marked *(validated)* were checked against the actual engine/SRP code or measured; the rest
is design to be validated in the milestone that implements it.

---

## 1. Constraints that shape the design

| Constraint | Consequence |
|---|---|
| No modification of Unity packages | Only public extension points: HDRP Custom Pass, BatchRendererGroup (BRG), RenderGraph, Shader Graph, `RenderPipelineManager` callbacks. |
| HDRP owns the GBuffer, stencil layout, depth pyramid and motion vectors as RenderGraph-internal textures | We cannot bind the GBuffer MRT from a Custom Pass. Anything that must write GBuffer has to be drawn **by HDRP itself** in its GBuffer pass → BRG draws. |
| HDRP `CustomPassInjectionPoint.BeforeRendering` runs right after the depth clear, before depth prepass/GBuffer *(validated: HDRenderPipeline.Prepass.cs:317)* | VG raster (visibility buffer + depth) happens here; HDRP then depth-tests all regular opaques against VG depth. |
| BRG in 6000.4 exposes `BatchDrawCommandProceduralIndirect` with a GPU visible-instance buffer and GPU indirect args *(validated: UnityEngine.CoreModule)* | GPU-driven procedural draws go through **every** HDRP pass (depth prepass, GBuffer, forward, motion vectors, shadows, picking) with zero per-instance CPU work. |
| HDRP Shader Graph supports "Add Custom Velocity" (`_ADD_CUSTOM_VELOCITY`) in the motion-vector pass *(validated: MotionVectorVertexShaderCommon.hlsl:212)* | Moving VG instances get correct object motion vectors without patching HDRP. |
| 64-bit atomics (SM 6.6) are not exposed by Unity's HLSL pipeline on every backend | SW raster needs capability detection (`SystemInfo`, DXC `#pragma require int64bufferatomics`) and a HW-only fallback. |

## 2. High-level pipeline

```
 Offline (Editor)                              Runtime (per frame, all GPU-driven)
 ────────────────                              ──────────────────────────────────
 Mesh ─► .vgmesh importer                      CPU: instance/transform deltas → dirty-range upload
        ─► native builder (C++, meshopt)            streaming: readback → prioritise → load → upload
           clusters (≤128 tri)                 GPU, per view (camera / cascade / light face / probe):
           groups (8–32 clusters)                1. instance cull (frustum, HZB prev, distance)
           DAG (monotonic errors/spheres)        2. hierarchy traversal (persistent threads, work queue)
           BVH forest over groups                3. cluster cull + LOD cut + raster bin (HW / SW)
           quantised pages (128 KB)              4. raster → 64-bit visibility buffer + depth
        ─► VirtualGeometryMesh (blob)            5. HZB build → phase 2 re-test of rejected work
                                                 6. material classify (tiles) → material resolve via BRG
                                                    draws inside HDRP's own GBuffer/forward passes
```

## 3. Offline build (M1 — implemented)

* **Native builder** (`Native~/`, C++17, meshoptimizer 1.2 MIT, statically linked CRT) exposes a
  small C ABI (`vgeo_builder.h`). The editor loads a *shadow copy* of the DLL, so the DLL can be
  rebuilt while Unity runs.
* **Preparation**: split vertices shared by several material slots (every vertex belongs to one
  material), quantise positions to a global power-of-two grid *before* simplification (so every
  encoded vertex is bit-exact and shared boundary vertices are identical across clusters →
  crack-free by construction), weld identical vertices, build simplification attributes.
* **Clusters**: `meshopt_buildMeshletsFlex`, ≤128 triangles / ≤128 vertices, material-pure.
* **Groups**: `meshopt_partitionClusters` (METIS-like graph partitioning on shared vertices, with
  spatial tie-breaking), target 16 clusters.
* **Simplification**: `meshopt_simplifyWithAttributes` (normals, UV, colour weighted; UV/UV1/
  normal/material seams *protected*), group boundary vertices *locked*, permissive mode, sloppy
  fallback for stuck groups (error amplified ×2).
* **DAG invariants** (checked by tests): `error(parent) ≥ error(child)` and parent LOD sphere
  contains child LOD sphere, so the LOD decision is made independently per cluster:

  ```
  coarsen(G)  = projectedError(G.sphere, G.error) ≤ threshold
  render(C)   = resident(C.group) ∧ ¬coarsen(C.group) ∧ (C is source ∨ coarsen(C.refined) ∨ ¬resident(C.refined))
  ```
  Residency must be *upward-closed* (a page is resident only if the pages holding its coarser
  parents are); pages carry dependency lists for that.
* **Hierarchy**: per-DAG-level BVH forest over groups (width 8); nodes store max error of the
  subtree so traversal can stop early.
* **Pages**: terminal groups first (nothing coarser represents them), then coarse → fine,
  spatially sorted inside a level, packed into 128 KB pages; page 0 is closed at 32 KB. The root
  pages (up to the last terminal group) are always resident and form a complete coarse mesh; every
  dependency points to an earlier page (M7).
* **Encoding (v2, M7)**: 64-byte cluster headers, Cuthill–McKee vertex order, per-triangle
  (base − anchor, delta, delta) indices with a 7-bit anchor per 32 triangles, tangents as an 8-bit
  angle around the decoded normal; random access everywhere (a triangle = two loads).
* **Determinism**: per-group work runs in parallel, results are merged in group order;
  bit-identical blobs across runs and thread counts (tested).
* **Incremental**: the `.vgmesh` ScriptedImporter depends on the source asset artifact, its own
  settings and a custom dependency hashing the native DLL → the AssetDatabase caches results
  (and the Accelerator can share them).

Binary layout: see [DataFormat.md](DataFormat.md).

## 4. GPU data (M2+)

All buffers are `GraphicsBuffer` (Raw / Structured). Every layout is mirrored in
`Runtime/ShaderLibrary/VgFormat.hlsl`.

| Buffer | Content | Size / growth |
|---|---|---|
| `VG_MeshTable` | per VG mesh: offsets of its group/node tables in the global tables, root page slot, level count, bounds | append; small |
| `VG_Groups`, `VG_Nodes` | concatenated always-resident tables of all loaded meshes (48 B / 32 B each) | append / free-list |
| `VG_PagePool` | ByteAddressBuffer: packed root pages of every mesh + N fixed 128 KB slots; page data copied verbatim from the blob / page file | fixed = memory budget (M7) |
| `VG_PageOffsets` | per (mesh, page): pool byte address or ~0 (not resident) | 4 B per page |
| `VG_Instances` | per instance: localToWorld (3x4), prev localToWorld, mesh id, flags, material table offset | free-list, dirty-range upload |
| `VG_ViewData` | per view: view/proj (jittered + unjittered), prev VP, frustum planes, LOD scale, HZB size, flags | per frame |
| `VG_WorkQueue` | node/cluster work items for persistent-thread traversal (uint2 each) | fixed capacity + overflow counter |
| `VG_VisibleClusters` | (instance, cluster, view) triples for HW raster bins and SW raster | fixed capacity |
| `VG_IndirectArgs` | procedural-indirect args per (view, material bin, raster path) | small |
| `VG_VisBuffer` | `RWTexture2D<uint2>` (or `RWStructuredBuffer<uint64_t>`): depth(32) ‖ instance(…) ‖ cluster ‖ triangle | screen-sized |
| `VG_HZB` | depth mip chain (max-reduce, reversed-Z aware) | screen-sized |
| `VG_Feedback` / `VG_FeedbackOut` | per-page max priority + list of pages reported this frame; gathered (page, priority) pairs read back asynchronously (M7) | pages + list capacity |

## 5. Pass graph per SRP

### 5.1 HDRP (primary)

As implemented in M7 (items marked *(Mx)* arrive in later milestones):

```
beginContextRendering                                         ─ before any culling of the frame
  └ streaming (M7): consume feedback readbacks → schedule loads / evictions → commit finished
    page reads into pool slots (bounded MB per frame) → upload the page table

BRG culling callback, per camera and per shadow split        ─ HDRP culls every camera first
  └ VG.CullView (VgCull.compute): instance cull → BVH levels → cluster cull + LOD cut
      every group item reports its page (usage / request, priority = projected error) (M7)
      visibility-buffer cameras: clusters of resolve-capable bins go to the camera's own
      VG_Visible region (single-sided from the front, double-sided from the back) and are NOT
      expanded; PrepareRaster writes the raster draw args. Everything else is expanded (M2).
      M4 phase 1: instances / nodes / clusters are tested against the camera's previous-frame
      HZB; occluded ones go to the camera's deferred lists.
      Shadow splits (M6): shadow-capable bins are not expanded; their records are compacted into
      VG_ShadowRecords and their triangles written as indices only. Splits of cameras that run
      the AfterOpaqueDepthAndNormal pass are only placeholders here (empty args): they are culled
      later against the camera's receivers.

BeforeRendering (global Custom Pass "VGeo Visibility Buffer") ─ right after HDRP's depth clear
  ├ VG.OccluderDepth     (M4) DepthOnly/DepthForwardOnly of regular opaque renderers → depth
  ├ VG.RasterVisBuffer   2 × DrawProceduralIndirect (Cull Back / Cull Off), 384 vertices per
  │                      visible cluster, vertex pulling from the page pool
  │                      → R32G32_UInt visibility buffer + HDRP camera depth
  ├ VG.RasterSW          (M5) compute raster of small clusters (raster list 2), 64-bit InterlockedMax
  ├ VG.MergeSW           (M5) SW tiles → visibility buffer + depth (SV_Depth, normal depth test)
  ├ VG.BuildHZB          (M4) farthest-depth pyramid of that depth (scratch)
  ├ VG.CullPhase2        (M4) deferred instances / nodes / clusters vs the current HZB
  ├ VG.RasterVisBuffer   (M4) phase-2 draws (list entries after the phase-1 sizes)
  ├ VG.RasterSW/MergeSW  (M5) phase-2 software clusters
  └ VG.Classify          (VgClassify.compute) 8×8 tiles → unique bins per tile → per-bin tile
                         ranges + ProceduralIndirect args

HDRP GBuffer pass                                             ─ HDRP's own pass and state
  └ one BRG ProceduralIndirect draw per resolve bin, material = runtime twin of the bin's
    HDRP/Lit material using Hidden/VGeo/LitResolve:
      vertex: bin = draw's BRG visibleOffset (GetDOTSIndirectVisibleIndex) → the bin's tiles
      pixel:  visibility buffer → cluster, triangle → 3 decoded vertices → view-ray/triangle
              intersection (perspective-correct barycentrics, position) → FragInputs →
              HDRP Lit's GetSurfaceAndBuiltinData → GBuffer + stencil; SV_Depth = rasterised depth

AfterOpaqueDepthAndNormal (global Custom Pass "VGeo After Depth")  ─ after HDRP's GBuffer
  ├ VG.BuildHZB          (M4) HZB of the complete opaque depth → camera history (next frame's phase 1)
  ├ VG.ShadowReceivers   (M6) per camera tile depth, then per split (16 per batch) the receiver
  │                      pyramid: farthest light depth of the camera-visible volume per texel
  └ VG.CullView          (M6) the camera's deferred shadow splits: cull + LOD with receiver culling,
                         shadow-record compaction and index write

HDRP shadow pass                                              ─ after BuildGPULightList
  ├ per split: two BRG indexed indirect draws of the arena index buffer (Cull Back / Off) with
  │ Hidden/VGeo/ShadowRaster: SV_VertexID = record << 7 | vertex → decode that position only (M6)
  └ expansion draws for bins whose ShadowCaster is not plain depth (alpha test, displacement…)

endContextRendering
  └ VG.StreamingFeedback (M7): gather (page, priority) pairs → AsyncGPUReadback (every frame while
    pages are requested or loading, every 4th frame in a steady state)
```

Why the material resolve goes through BRG rather than a Custom Pass: the GBuffer MRT, stencil
bits (receive decals, SSR, SSS, lighting-model split) and the decal/rendering-layer contract are
produced by HDRP's material passes. Letting HDRP draw a VG "resolve" draw in its real GBuffer
pass keeps decals, SSS, SSR, APV/probes, rendering layers and HDRP debug views working with no
HDRP change. Per-material rejection uses the tile lists (coarse) plus a per-pixel `clip` on the
material bin (fine).

Details that matter:

* **Depth.** The raster writes HDRP's depth buffer before the depth prepass, so every later pass
  (decals, SSAO, contact shadows, regular opaques' `LEqual`) sees VG depth. The resolve outputs
  `SV_Depth` = the exact rasterised value stored in the visibility buffer, so its `LEqual` test
  passes only where VG is still front-most after regular opaques are drawn.
* **Texture derivatives.** HDRP Lit samples with implicit derivatives. Pixels of other
  triangles evaluate their own triangle (continuous UVs across the mesh); pixels without VG borrow
  a 2×2-quad neighbour's triangle and evaluate it along their own ray, so derivatives stay
  meaningful at silhouettes. A quad without any VG is discarded as a whole.
* **Which cameras.** Game and Scene View cameras whose HDRP frame settings are deferred without
  MSAA. Culling runs before HDRP hands out the frame's `HDCamera` (and render requests use a
  separate history channel), so the custom pass records each camera's capability and culling on
  the next frame uses it; a camera's first frame is rendered through expansion.
  `VgWorld.LastVisibilityDecision` reports the reason for the last camera.
* **Which materials.** `VgWorld.IsResolveCapable`: HDRP/Lit, opaque, no alpha test, no
  displacement/tessellation/depth offset. Other bins stay on expansion inside the same camera.
* **Occlusion (M4).** Phase 1 uses the previous frame's HZB (built from VG *and* regular
  meshes), phase 2 re-tests only what phase 1 deferred against an HZB of the current frame's
  depth, so the final image is identical to rendering without occlusion (tested). Regular opaque
  meshes are drawn depth-only before the VG raster so they occlude VG in phase 2 as well; without
  that, everything hidden only by a MeshRenderer wall would come back in phase 2. A cluster is tested
  when phase 2 can draw its bin (`VG_BIN_OCCLUDABLE`), an instance and its BVH nodes when it can draw all
  their bins. The bounds test projects the sphere exactly (tangent planes, no box around it) and reads at
  most 3 x 3 texels of the level below the one that covers the rectangle.
* **Occlusion on URP.** Three things differ from HDRP, whose depth prepass runs before the visibility pass:
  the clusters the visibility buffer does not draw - the large triangles of the hybrid direct raster, usually
  the walls next to the camera - reach URP's depth only later, so the visibility pass draws their depth first
  (batch layer 26, then the regular renderers of `occluderLayers`); expanded bins (alpha-tested, transparent,
  Simple Lit, custom shaders, `directRaster` All) are culled too (`occlusionExpanded`): phase 2 expands what it
  recovers into the draw args of a second view slot, read by a second set of indirect draws; and a view that hides
  too little stops paying for it (`occlusionAutoThrottle`: 8 measured frames below `occlusionMinHiddenClusters`, then
  one try every 16 frames; hidden instances and BVH nodes count with the clusters their mesh draws at the LOD error,
  `VgLodCut.FitClusterCount`).
  When nothing was deferred, phase 2 and its HZB are empty indirect dispatches. Cameras with MSAA, XR cameras and
  shadow maps have no occlusion culling on URP.
* **Which expanded materials are culled (URP).** Hidden geometry may only be skipped when its material cannot show
  behind the depth and does not move vertices out of the cluster's bounds; a material does not tell that of a Shader
  Graph or custom shader. So the shaders that qualify are listed (`HiddenByDepth`: PURR/Lit, URP Lit, Complex Lit,
  Simple Lit, Baked Lit, Unlit - without vertex displacement and tessellation, with ZTest LEqual / Equal, without a
  distortion that ignores the depth), any other joins with the tag `"VGeoOccludable" = "True"` (in the sub-shader, or
  `Material.SetOverrideTag`; in players call `VgWorld.RefreshMaterial` after a change), `"False"` exempts a material.
  Only the expansion of these bins is drawn ahead as occluder depth too (batch layer 26, the others 27): a shader with
  ZTest Less or without depth write would fail against it, or hide what it must not.
* **Software raster (M5).** Clusters whose projected bounding sphere is smaller than
  `swRasterThreshold` pixels (and that do not approach the near plane) are rasterised by a compute
  shader: vertices projected once per cluster into group-shared memory, one thread per triangle,
  8.8 fixed-point int64 edge functions, `InterlockedMax(depth << 32 | id)` into a 64-bit per-pixel
  buffer. `VG.MergeSW` then writes those pixels into the visibility buffer and depth with a normal
  depth test, only over the 8×8 tiles the software raster touched. Requires DXC and SM 6.6 64-bit
  buffer atomics (D3D12 / Vulkan); otherwise every cluster stays hardware.
* **Shadows (M6).** HDRP renders shadow maps after `AfterOpaqueDepthAndNormal`
  (`RenderPrepass` → `BuildGPULightList` → `RenderShadows`), so a camera's shadow splits can be
  culled with the camera depth of the *same* frame. A light's splits are culled right after its
  camera inside one `Cull()` call, which identifies the owning camera. Receiver culling keeps a
  caster only if its nearest light depth is in front of the farthest receiver in its dilated
  light-space footprint; receivers are the camera's whole visible volume (every view ray from the
  near plane to the opaque depth, so transparent surfaces and volumetric fog keep their casters) or,
  optionally, only the opaque surfaces. Cached shadow maps (update mode other than every frame),
  cameras whose pass has not run and custom-pass-less cameras fall back to BRG-time culling.
  Shadow-capable bins (HDRP/Lit without alpha test, displacement, tessellation, depth offset) are
  drawn from indices only: the vertex shader decodes the position of `SV_VertexID` from the
  record's cluster; shared vertices hit the post-transform cache (the first version pulled 384
  vertices per cluster like the visibility-buffer raster and made the shadow pass 2.5× slower).
* **Creation is exception-safe.** A failure while creating the GPU world (for example a compute
  shader whose import lags behind a script reload) releases everything already allocated and is
  retried after 5 s. (Found the hard way in M5: retrying a throwing constructor every frame leaked
  ~300 MB of GPU memory per attempt until D3D12 removed the device.)
* **Why `visibleOffset` and not `startVertex`.** Whether `SV_VertexID` includes the draw's
  `startVertex` is not portable; on D3D12 BRG procedural draws it does not (measured). The
  instance visibility buffer holds instance 0 in every entry, so `visibleOffset = bin` costs
  nothing and gives the vertex shader its bin.

### 5.2 Hardware fallback path (M2; also the path for features that cannot read the vis-buffer)

BRG procedural-indirect draws of the *visible clusters themselves* (vertex pulling: `SV_VertexID`
→ cluster/triangle/corner, decode from the page pool). HDRP renders them in depth prepass,
GBuffer, forward, motion vectors, shadows, picking and selection outline. This is the M2 raster
path and remains the permanent fallback for: forward-only/transparent materials, custom
passes that `DrawRenderers`, ray-tracing-off reflection probes, and devices without the vis-buffer
path.

### 5.3 URP (M10)

Same GPU core. Raster via `ScriptableRendererFeature` + RenderGraph pass at
`BeforeRenderingPrePasses`; material resolve via BRG draws in URP's GBuffer (deferred) or
Forward+ pass. URP-specific shader includes for the VG Shader Graph nodes.

## 6. Feeding every SRP feature

| Feature | How it is fed |
|---|---|
| GBuffer | Material resolve = the material's own GBuffer pass (BRG draw) |
| Depth | `VG.RasterVisBuffer` writes HDRP's depth at BeforeRendering; resolve draws output the same depth (`SV_Depth`) so `LEqual` passes and regular opaques occlude correctly |
| Stencil (decals, SSR, SSS, deferred lighting split) | Written by the material's GBuffer pass state |
| Motion vectors | Static: HDRP camera MVs from depth. Moving: object MV via SG "custom velocity" from `prevLocalToWorld` (instance buffer) |
| TAA / DLSS / FSR / XeSS | Jittered projection in view data; unjittered for MV; nothing VG-specific beyond correct MVs |
| Decals | DBuffer is sampled by the material's GBuffer pass (resolve draw) — works because it *is* HDRP's pass |
| Rendering layers | BRG `BatchDrawCommand` carries `renderingLayerMask` per bin (bins split by mask) |
| APV / light probes | BRG metadata / per-instance probe data; SG reads APV with the reconstructed world position |
| Lightmaps | M9: lightmapped instances in bins of their own (twin variant `VG_LIGHTMAP[_DIR]` → HDRP's `LIGHTMAP_ON` path); per-pixel `unity_LightmapST` / index from the instance (`VG_InstanceLightmaps`, `lightmapIndex`); UV1 encoded in pages; lightmaps copied into texture arrays |
| Reflection probes | HDRP's GPU light loop (clustered) — nothing per object |
| Fog / volumetrics | Screen-space, reads depth — nothing VG-specific |
| Shadows | Separate culling/LOD per light view (BRG light views), texel-based error |
| Ray tracing / path tracing | Proxy mesh (chosen LOD) registered in the RTAS via `RayTracingAccelerationStructure` (M9) |
| GI bake | Proxy LOD mesh submitted to the baker (M9) |

## 7. Culling & LOD (M2, M4)

* Two-phase occlusion culling exactly as in Nanite: phase 1 tests instances → nodes → clusters
  against last frame's HZB (reprojected with previous view), draws the visible set; HZB from this
  frame's depth; phase 2 re-tests the phase-1 rejects and draws the newly visible.
* Frustum, backface cone (meshopt cone, s8), small-object and distance culling.
* Hierarchy traversal: persistent-thread compute with a global MPMC queue (node items and cluster
  batches); falls back to a fixed number of multi-dispatch levels when persistent threads cannot
  be used safely (no forward-progress guarantee on some drivers).
* Per view: main camera, each cascade, point-light faces, probes, planar reflections. LOD error is
  in pixels (camera) or texels (shadows).

## 8. Rasterisation (M2, M5)

* HW: procedural indirect draws, 128×3 vertices per cluster instance, triangles beyond the
  cluster's count are culled in the vertex shader (NaN position). Mesh shaders are not exposed by
  Unity's public API → documented limitation.
* SW: compute rasteriser for clusters whose triangles are ≈ pixel size (threshold setting),
  64-bit `InterlockedMax` into the visibility buffer. Requires SM 6.6 int64 buffer atomics (D3D12)
  / `VK_EXT_shader_image_atomic_int64` (Vulkan). Detection at startup; fallback to HW only.
* Both paths write the same visibility buffer encoding and depth → no seams.

## 9. Streaming (M7 — implemented)

* **Pool.** One raw buffer: the root pages of every registered mesh packed at the start (always
  resident: 32 KB–ish per mesh plus pages holding stuck groups), then fixed slots of the largest
  page size. The pool size is the budget (`streamingPoolMB`); `VG_PageOffsets` maps each page to
  its pool address or ~0. Since M8 meshes are registered and released incrementally (first-fit
  ranges of the group / node / page tables and of the root region, page ranges added to and removed
  from the residency manager): replacing a mesh keeps every other streamed page resident; only a
  full table or root region triggers a rebuild.
* **Traversal.** Unchanged BVH traversal (all group and node tables are resident); `CullClusters`
  renders a cluster only if its group is resident and falls back to it when its refined group is
  not: `render(C) = resident(G) ∧ ¬coarsen(G) ∧ (source ∨ coarsen(R) ∨ ¬resident(R))`. Residency is
  upward-closed, so every cut is complete and crack-free — a missing page is coarser detail,
  never a hole.
* **Feedback.** Every group item (camera, shadow splits, phase 2) reports its page with the group's
  projected error: `InterlockedMax` into a per-page word; the first report of a page in the frame
  appends it to a list. At the end of a context render `GatherFeedback` compacts (page, priority)
  pairs for `AsyncGPUReadback` and clears the words. Steady state (nothing requested or loading):
  gathered every 4th frame.
* **CPU (`VgPageResidency`, unit-tested without a GPU).** Reports of resident pages refresh their
  LRU time; reports of missing pages become requests, and missing ancestors inherit the priority
  (parents load first). Loads start in priority order up to the free staging buffers; a slot comes
  from the free list, else from the least recently used page without resident or loading
  dependents unused for 2 frames, else from a used page whose priority is at most half the
  request's (hysteresis, no thrashing). A load is committed only when its dependencies are
  resident; a failed read cancels its loading dependents too.
* **I/O.** Page files are read with `AsyncReadManager` into 128 KB staging buffers (embedded pages
  are copied), committed with `GraphicsBuffer.SetData` within `streamingUploadMBPerFrame`, always
  before the frame's first culling pass, so a frame's records only reference pages resident for the
  whole frame.
* **Storage.** Imported assets keep the resident prefix; the streamable pages are a side file of
  the import artifact (resolved through `AssetDatabaseExperimental` + `VirtualFileSystem`), copied
  to StreamingAssets for player builds by `VgPageFileBuildStep`.

## 10. Terrain (M8 — implemented)

* **HLOD quadtree of VG meshes.** A Unity Terrain becomes leaves of `tileQuads`² heightmap quads
  (grid mesh, Unity's quad diagonal, hole quads removed, heightmap normals) and internal nodes over
  2 × 2 children up to one root. An internal node is built from its children's *uniform-error cut*
  with about ¼ of their triangles; the error of that cut is the node's `sourceError` (floor of every
  LOD error of its DAG) and its switch error.
* **Crack-free by construction.** Every node locks its outer border at full resolution in every
  simplification step (builder `vertexLock` input); all nodes share the terrain's local space,
  instance transform and quantisation grid (y: about twice the 16-bit height step; x/z: the sample
  grid, `positionPrecisionXZ`), so neighbours at any HLOD level and DAG cut share bit-identical
  border vertices. When an inner vertex collapses onto a border vertex, the border polyline survives
  in a vertical "fin" (three consecutive border vertices) and the surface meets it along a chord; the
  union stays closed (every edge used an even number of times — tested). Identical fin pairs of two
  children are dropped from their parent's source.
* **Instance-level switch (GPU, per view).** Switch records (world sphere, error) in
  `VG_LodSwitches`; an instance is drawn iff `¬coarsen(parent record) ∧ coarsen(own record)`. A child
  tests the very record its parent tests, so the decisions are exact complements (never a hole), and
  records are monotonic up the tree (sphere containment, error), so exactly one node per path is
  drawn. Camera, shadow splits and phase 2 select independently. Both sides of a switch are cuts
  within the pixel threshold, so switching is a sub-pixel change — provided the children's pages are
  resident: camera views (phase 1, streaming on) also traverse children whose parent would switch
  at half the pixel threshold, with `VG_PREFETCH_BIT` in their queue items, only to report page
  feedback (nothing drawn). Terrain tiles never use the software raster (`VG_MESH_HW_RASTER`).
* **Material.** `Hidden/VGeo/TerrainLitResolve`: HDRP TerrainLit's own splat blending
  (`TerrainLit_Splatmap.hlsl`: 4/8 layers, height or density blend, normal and mask maps) in the
  visibility-buffer resolve; UVs from the position (`VG_MESH_UV_FROM_XZ`), shading normals per pixel
  from `TerrainData.heightmapTexture` (LOD-independent, like Unity's instanced per-pixel normals).
  HDRP/TerrainLit has no DOTS-instancing variant and keeps its layer properties outside
  `UnityPerMaterial`, so BRG cannot draw it: bins use a generated HDRP/Lit fallback with a baked base
  map (`Hidden/VGeo/TerrainBaseMap`) for expansion views and shadows, and the terrain registers
  the resolve material as the bin's resolve override (`VgWorld.SetResolveOverride`).
* **Import.** `.vgterrain` sidecar (TerrainData GUID + settings) → `VirtualGeometryTerrainData`
  (node table) + one `VirtualGeometryMesh` sub-asset and page file per node. The converter adds
  `VirtualGeometryTerrain`, which stops Unity drawing the heightmap (trees, details and the
  TerrainCollider stay Unity's); reverting removes the component.
* **Runtime edits.** `SetHeights` / `ApplyCrater` write a CPU copy; the affected leaves (samples
  dilated by one for normals) and their ancestors are rebuilt on a worker thread by the native
  builder (runtime-callable since M8; players load the copy the build step puts next to the
  executable), swapped in place (incremental registration), and the TerrainData (collider, heightmap
  texture) is updated one frame later — in the first frame that renders the new geometry. An
  incremental rebuild produces exactly the blobs of a full rebuild (tested).

## 11. Dynamic objects, destruction, ray tracing proxies (M9 — implemented)

* **Object motion vectors (visibility-buffer path).** Instances keep the previous frame's transform
  (`prevLocalToWorld`, flag `moving`). `VgWorld.BeforeFrame` runs the transform trackers before the
  instance upload (no one-frame lag); a frame is `Time.frameCount` in Play Mode (game and scene views
  of one frame see the same motion) and every context render in Edit Mode. Bins holding a moving
  instance draw their resolve with `BatchDrawCommandFlags.HasMotion` in a `MotionVectorGenerationMode.Object`
  range; the resolve shaders' `MotionVectors` pass re-intersects each pixel's triangle
  (`VgResolveCommon.hlsl`), projects the mesh-space point with the previous transform and
  `UNITY_MATRIX_PREV_VP`, writes HDRP's encoding and stencil bit `ObjectMotionVector`; static pixels
  keep camera motion. The expansion path (non-resolve materials) has camera motion only.
* **Transform tracking.** `VgTransformTracker`: a Burst job over a `TransformAccessArray` compares
  every dynamic renderer's matrix with the previous frame and computes the instance fields of the
  changed ones (inverse, scale, sphere); the main thread copies them.
* **Proxies.** `VgProxy.Extract(mesh, budget)`: the finest uniform-error DAG cut under a triangle
  budget as a regular `Mesh` (sub-mesh per material). `VirtualGeometryRenderer.RayTracingProxyTriangles`
  adds a hidden child `MeshRenderer` with `forceRenderingOff` (never rasterised; HDRP's RTAS includes
  it: ray-traced shadows, reflections, GI and path tracing see VG objects).
* **Destruction.** `VgFracture` (Voronoi, closed pieces: cuts computed once per welded edge, cap
  loops chained by position ids, holes bridged, ear-clipped caps in an interior sub-mesh);
  `.vgfracture` sidecars import every piece as a streamed VG mesh plus a convex collider source;
  `VirtualGeometryDestructible.Break` swaps the intact instance for rigid-body pieces (no runtime build).
* **Baked lightmaps (follow-up).** Bins are keyed by (material, lightmapped). A lightmapped bin's
  resolve twin compiles HDRP's `LIGHTMAP_ON` path with `unity_LightmapST` / `unity_LightmapIndex`
  redirected to per-pixel values of the resolved instance (`VgResolveLightmap.hlsl`); the scene's
  lightmaps are copied into texture arrays on the twins (`VgWorld.Lightmaps.cs`).
* **Shadow cost (follow-up, Terrain Sample demo).** Shadow LOD is bounded by the owner camera's LOD
  (`shadowCameraLod`: the coarser of shadow-texel and camera-pixel error, `_LodCamera`); the
  receiver-culled splits of a camera are culled in one set of dispatches (`batchShadowCulling`:
  split index in bits 28–30 of the work items, `VG_SplitViews`, per-split counter blocks, bin
  counts, record / list sub-regions of region 0); occluder depth skips alpha-tested renderers;
  `shadowRasterShaders` opts opaque non-Lit shaders into the shadow raster.

## 11b. Shader Graphs and foliage (M10, M11 — implemented)

* *Generated variants* (M10): every pass of a Shader Graph pulls its vertices from the page pool
  (`VgPulled.hlsl`) with per-instance object matrices (a second BRG batch); opaque graphs without a
  moving vertex stage are shaded by the visibility-buffer resolve (`VG_RESOLVE`: the three corners
  through the graph's `VertMesh`, varyings interpolated with ray-intersection barycentrics).
* *Programmable raster* (M11): alpha-clipped / vertex-animated graphs rasterise into the visibility
  buffer with their `VgVisBuffer` pass (a patched DepthOnly pass drawn by the visibility custom
  pass's renderer list); with hardware barycentrics (D3D12 / Vulkan / Metal) it also writes
  `_VgBaryBuffer` and their resolve interpolates with those and the raster depth, never evaluating
  the moved positions.
* *Terrain trees / details* (M11): instances of the prototypes' LOD meshes with HLOD switch records
  placed like Unity's LODGroup (prefab root scale, `lodBias`), SpeedTree smooth LOD morph
  (`VgLodSwitch.morphStart`), density LOD for details, SpeedTree 8 wind re-implemented from the
  wind asset's configuration (`VgSpeedTreeWind.cs`, one BRG batch per wind slot, `VgWorld.Wind.cs`).
* *LOD crossfade* (M11 follow-up): `LODGroup.animateCrossFading` as per-camera GPU state of each
  switch record (`UpdateLodFade`), both sides drawn while a switch is younger than the fade and
  dithered by the programmable raster; the fade band of `fadeTransitionWidth`.
* *Motion of animated vertices* (M11 follow-up): the programmable raster writes a motion target from
  the vertex graph at the previous frame's time and SpeedTree wind history; the resolve's
  MotionVectors pass copies it into HDRP's motion-vector buffer.
* *Shadow casters at ray tracing quality* (M11 follow-up): directional splits are bounded by the owner
  camera's frustum extruded toward the light, since HDRP's "Extend Shadow Culling" widens the split
  planes to the far plane.

## 11c. Terrain virtual texture and virtual shadow maps (M12, M13 — experimental, off by default)

* *Runtime virtual texture of VG terrains* (M12, `VgWorld.Rvt.cs`, `VgRvt.compute`, `VgRvt.hlsl`):
  the terrain resolve samples a cache of its blended surface instead of running TerrainLit's splat
  blend per pixel. Feedback: a compute pass over the visibility buffer (1 pixel per 4 × 4 block,
  jittered) marks the tiles the resolve will read (mip from the UV footprint, like the resolve) and
  appends new ones to a list read back asynchronously; `VgRvtResidency` (LRU, coarse first, budget per
  frame, pinned top mips) picks the bakes; the terrain's own resolve material bakes a tile with its
  `VgRvtBake` pass (splat blend at the tile's texel footprint + heightmap normal) into the atlas;
  a scatter kernel updates the page table. The resolve (`VG_TERRAIN_RVT`) walks up the page table to
  the nearest resident mip, blends two mips with anisotropic taps and keeps the direct blend where the
  cache is coarser than the pixel (close range), crossfaded over one mip.
* *Virtual shadow maps* (M13, `VgWorld.Vsm.cs`, `VgVsm.compute`, `VgVsmRaster.shader`,
  `VgVsmComposite.shader`, `VgHdrpShadowRequests.cs`): HDRP samples only its own shadow atlas, so VG
  casters of every-frame lights are cached in 128 × 128 pages of a physical pool and copied into the
  atlas by a composite draw inside HDRP's shadow pass. A cache entry per (light, split, camera) reads
  HDRP's shadow request of the split (render matrices, resolution, slope bias, z-clip; internal
  storage via reflection with field offsets). Needed pages = the camera's receivers (the M6 receiver
  pyramid) within one page; dirty = needed and never rendered, invalidated by a caster sphere
  (moved / added / removed instances, old and new bounds) or stale (streaming commits); cascades that
  follow the camera in texel steps keep a global texel grid (toroidal page table) and anchor-frame
  depth, so scrolling reuses every page still inside. Dirty pages are culled with a "dirty pyramid" in
  place of the receiver pyramid (shadow-raster bins only, texel LOD) and rasterised by a UAV-only draw
  (`InterlockedMax` of ordered depth keys, HDRP's slope bias); every other bin keeps its per-frame
  culling (alpha-tested, animated, displaced materials) and draws into the atlas on top. HDRP's
  cascades are not texel-snapped: pages live on the anchor frame's grid and the composite applies
  the sub-texel offset.
* Both are validated (render tests) but measured slower or equal in every test scene (Milestones.md
  M12 / M13 results): the direct terrain blend and VGeo's per-frame shadows are already cheap, the
  caches' bookkeeping is not free, and HDRP refits its shadow matrices per frame in cinematic
  content. They stay opt-in settings.
* *Sun shadow clipmap* (M13b prototype, PHRR P2; `VgWorld.SunClipmap.cs`, `VgSunClipmap.hlsl`, `VgSunGlobals.cs`):
  VGeo's own shadow of the sun instead of feeding HDRP's atlas - clipmap levels of
  doubling texel size around the camera on a world-fixed texel grid (M13 entries: pool, LRU,
  invalidation, dirty pyramid, page raster), pages requested from the camera depth (level by pixel
  footprint), sampled by `GetDirectionalShadowAttenuation` - natively in PHRR (in M13b through an
  optional 15-line patch of an embedded HDRP). Crisper contact shadows of VG casters. The patched shaders bind the
  clipmap's globals in every lighting draw: they fall back to domain-lifetime dummies whenever VGeo's buffers go away.
  PHRR P2 (`VgWorld.PageAlpha.cs`): alpha-tested casters are in the pages too - a bin whose alpha test is "a texture's
  alpha on uv0 against a threshold" (HDRP/Lit `_ALPHATEST_ON`; graphs with a "Base Map" and "Alpha Clip Threshold")
  gets `VG_BIN_PAGE_ALPHA` and an R8 layer of a mask array (drawn once from the texture, read back, mips box-filtered
  and scaled per mip to keep the alpha-tested coverage, Castaño 2010); the page raster decodes uv0 of those records and
  skips what the mask rejects. Opaque graphs the shadow raster cannot take (vertex animation) are drawn in their rest
  pose; wind never moves shadows in the pages. The page raster also pushes casters away from the sun by their LOD error
  like the M14 shadow raster (a coarse terrain level shadowed the finer terrain the camera draws). What the pages cannot
  draw (billboards, transparent materials, MeshRenderers) needs `MinWithHdrp` (HDRP's cascades keep only those).

## 12. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| HDRP GBuffer pass state (ZTest/stencil) is owned by the material; resolve draws cannot use Nanite's material-depth `ZTest Equal` trick | extra per-pixel `clip` cost, early-Z lost for resolve draws | tile classification keeps rejected pixels to tile borders; conservative depth (`SV_DepthGreaterEqual`) where supported; measure in M3 |
| Shader Graph cannot sample textures with explicit gradients from the master stack | mip selection at triangle edges in the resolve pass | VG sampling subgraph nodes (custom function) using analytic derivatives; HW `ddx/ddy` of reconstructed attributes as default |
| Persistent-thread traversal can deadlock without forward-progress guarantees | GPU hang | bounded iteration count + multi-dispatch fallback path; validated per vendor |
| 64-bit atomics availability through Unity's shader compiler (DXC) | SW raster unavailable | runtime detection + HW-only path |
| BRG procedural indirect in every HDRP pass (motion vectors, picking, shadows) | missing features | validated first in M2 with a feature checklist |
| Unity lacks mesh shaders | HW path uses procedural expansion | acceptable: SW raster handles the tiny-triangle case where mesh shaders matter most |
| Memory footprint of the DAG (~2× source triangles) | disk/memory | M7: format v2 (−16–20 %) and streaming (GPU memory = the cut's pages, not the asset); an entropy-coded disk format is left (deflate of the bit-packed pages saves only 4 %) |

## 13. Milestone plan (see Milestones.md for measured results)

M0 architecture + baseline · M1 builder + debug views · M2 GPU culling + LOD + HW raster through
BRG · M3 visibility buffer + material resolve · M4 two-phase HZB occlusion · M5 SW raster ·
M6 shadows · M7 streaming + compression · M8 terrain · M9 dynamic/destruction/RT proxies ·
M10 tooling, tests, samples, URP (moved to M14) · M11 foliage (requested after the M9 terrain demo): alpha-tested
clusters in the visibility buffer (opacity per pixel in the raster, masked resolve), extra vertex
streams (SpeedTree wind data in uv2/uv3, colours) and vertex animation (wind) applied at raster and
resolve, conversion of terrain tree instances (SpeedTree) and possibly detail meshes · M12 runtime
virtual texturing of VG terrains · M13 virtual shadow maps · M14 tooling, samples, tests, URP.
