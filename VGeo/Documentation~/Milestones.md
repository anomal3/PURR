# Milestone reports

Test machine: AMD Ryzen 7 9700X (8C/16T), NVIDIA GeForce RTX 3060 12 GB, Windows 11, Unity
6000.4.4f1, HDRP 17.4.0, D3D12.

---

## M0 — research + architecture

**Plan**: validate the integration strategy against the actual HDRP/Unity sources before writing
runtime code; document data layout, pass graph, risks.

**Findings (validated in code)**

| Question | Answer | Where |
|---|---|---|
| Can a Custom Pass write depth before HDRP's opaque passes? | Yes: `BeforeRendering` runs right after the depth clear, before depth prepass and GBuffer | `HDRenderPipeline.Prepass.cs:317` |
| Can a Custom Pass bind HDRP's GBuffer? | No: GBuffer targets are RenderGraph-internal; `CustomPassContext` exposes color/depth/normal/motion only | `CustomPassContext.cs` |
| GPU-driven draws through every HDRP pass without HDRP changes? | Yes: BRG `BatchDrawCommandIndirect` / `BatchDrawCommandProceduralIndirect` with GPU args + GPU visible-instance buffer | `UnityEngine.CoreModule` 6000.4 |
| Is dispatching compute from the BRG culling callback legitimate? | Yes, Unity's own GPU Resident Drawer calls `Graphics.ExecuteCommandBuffer` after culling | `InstanceCuller.cs:2393` |
| Object motion vectors for procedurally positioned vertices? | SG "custom velocity" (`_ADD_CUSTOM_VELOCITY`) or the deformation path (`unity_MotionVectorsParams.x`, TEXCOORD4) | `MotionVectorVertexShaderCommon.hlsl:151,212` |
| Shadow LOD per cascade? | `CullingSplit.cullingMatrix` gives the split's view-projection → texel-space error | `UnityEngine.CoreModule` |

**Deliverable**: [Architecture.md](Architecture.md), [DataFormat.md](DataFormat.md).

**Baseline**: see M2 (the same scene is measured with regular MeshRenderers and with VG).

---

## M1 — offline cluster/DAG builder + debug visualisation

**Plan**: native builder (meshoptimizer) behind a C ABI, `.vgmesh` importer with incremental
caching, per-mesh toggle, CPU reference of the LOD rule, debug view, tests (determinism,
monotonicity, crack-free cuts, lossless source level, build speed).

**Risks identified up front**: cracks from quantisation (solved by quantising before
simplification), non-determinism from threading (solved by ordered merge), stuck groups on seam-heavy
meshes (permissive simplification + protected seams + sloppy fallback).

**Results** (procedural rocks: displaced icospheres with a UV seam and two material slots; native CLI
`Native~/build/Release/vgeo_cli.exe`, 16 threads):

| Source triangles | Build (16 thr) | Build (1 thr) | DAG levels | Clusters | B / source tri | B / stored tri | Cracks |
|---|---|---|---|---|---|---|---|
| 20 K | 19 ms | – | 14 | 354 | 20.8 | 10.4 | none |
| 82 K | 51 ms | – | 16 | 1 375 | 19.8 | 9.9 | none |
| 327 K | 216 ms | – | 18 | 5 414 | 19.0 | 9.5 | none |
| 1.31 M | 655 ms | 2 624 ms | 19 | 21 548 | 18.2 | 9.1 | none |
| 5.24 M | 3 020 ms | – | 22 | 85 974 | 17.4 | 8.7 | – |

* Determinism: bit-identical blobs across runs and thread counts (CLI `--runs`, EditMode test).
* DAG: triangle count halves per level (ratio 0.50), total stored triangles 2.00× source.
* Crack sweep: 9 view distances × {0.5, 1, 4} px — 0 open edges on every cut (EditMode test also
  covers random upward-closed resident page sets, i.e. streaming fallback).
* In Unity (1.3M rock with tangents): 1.27 s end-to-end import (extract + native 0.65 s).

**Open items / regressions vs targets**

* Memory: 17–21 B per *source* triangle (target ≤ 16). Per stored triangle 9 B. Remaining gains
  are planned for M7: strip-coded indices (≈ 21 → ≈ 6 bits/tri), 64-byte cluster headers,
  position precision per mesh class, LZ on disk.
* The DAG tail has several 2-cluster levels (one per material); harmless, slightly deepens the
  hierarchy.

---

## M2 — GPU culling + LOD cut + hardware raster through the SRP

**Plan**: GPU-resident mesh tables + page pool, instance buffer with dirty-range uploads, material
bins, per-view compute pipeline started from the BatchRendererGroup culling callback (camera and
every shadow split), vertex expansion into a GPU-written arena Mesh, one `BatchDrawCommandIndirect`
per (view, material bin). Unmodified HDRP/Lit materials render VG geometry in depth prepass,
GBuffer and shadow passes.

**Design decision (deviation from "vertex pulling in the shader")**: the M2 path *expands* visible
clusters into a standard-layout vertex/index arena instead of decoding in the material's vertex
shader. Reason: HDRP/Lit and arbitrary Shader Graphs read their vertex inputs from mesh buffers;
expansion makes every existing material work unmodified in every pass. Cost: 48 B per visible
vertex per view (arena budget is a setting, overflow is reported, never a crash). The M3
visibility-buffer path removes the expansion for the main view.

**Risks hit and fixed during bring-up**

* FXC rejects `GroupMemoryBarrierWithGroupSync` after an early exit that depends on a UAV read
  ("varying flow control") → `Expand` restructured, kernel validity now checked.
* Page pool sized without the 16-byte per-mesh alignment → `SetData` threw, the mesh table stayed
  uninitialised and the traversal read garbage node indices → **GPU fault (nvlddmkm 153), editor
  crash**. Fixed; bring-up now has a staged pipeline switch (`debugStopAfterStage`) for bisecting.
* `OnValidate` before `OnEnable` registered instances twice → guarded.
* BRG in raw-buffer mode requires zero visible-instance window parameters.

**Results** — benchmark scene `Assets/UNaniteTest/M2_Bench.unity`: 400 procedural rocks
(1.3M / 327K triangles, 2 material slots each) = **312.9 M source triangles**, directional light
with 4 shadow cascades, 1920×1080, Play Mode in the editor, 300 frames:

| | GPU frame (median / p95) | CPU frame (median) | Triangles rasterised |
|---|---|---|---|
| Baseline: 400 MeshRenderers (full-res meshes) | **421.5 / 500.6 ms** | 421.3 ms | 313 M × (camera + cascades) |
| VGeo M2 (VG, 1 px error) | **4.43 / 5.84 ms** | 4.52 ms | 1.69 M camera + 1.40 M shadows |

* VG cull + traversal + expansion for all 5 views: **0.74 ms GPU** median (1.02 ms p95).
* Page pool for both meshes: 32.9 MB (all pages resident; streaming is M7).
* Per view: camera 360 visible instances / 4 842 groups / 14 975 clusters / 1.69 M triangles;
  cascades 0–3: 357 K, 702 K, 306 K, 32 K triangles. No capacity overflow.
* Visual check: VG close-up matches the full-resolution meshes (silhouettes, surface detail, both
  material slots, shadows).

**What is left (tracked for later milestones)**

* Occlusion culling (M4); the visibility buffer / material resolve for the main view (M3).
* Motion vectors for moving instances (static instances use camera MVs), lightmaps, per-instance
  probe SH, rendering-layer and GameObject-layer filtering per instance (bins currently use
  layer 0 / all rendering layers), editor picking/selection outline for VG instances.
* Shadow LOD uses an assumed shadow-map resolution (setting) rather than HDRP's per-light value.
* Automated render-comparison crack test needs temporal effects disabled (auto exposure/TAA made
  the baseline capture unsuitable for pixel diffs).

**Added after M2 (on request): runtime debug views** — Scene View overlay "VGeo" and
`Tools/VGeo/Debug View/*`: Triangles, Clusters, Groups, LOD Level, Instances, Materials. The
expansion pass writes a debug id into the arena vertex colour and camera views draw every bin with
`Hidden/VGeo/DebugBRG` (shadows keep the real materials). Note for all forward-only helper
shaders: HDRP draws forward opaques with `ZTest Equal` against its depth prepass, so they need a
`DepthForwardOnly` pass (the first debug shader rendered nothing without it).

---

## M3 — visibility buffer + material resolve

**Plan**

1. Camera views of HDRP deferred cameras (Game / Scene) switch to the *visibility-buffer path*;
   every other view (shadow splits, reflection probes, previews, forward-only cameras, debug views)
   keeps the M2 expansion path.
2. Culling is unchanged up to the cluster pass. Visible clusters of *resolve-capable* material bins
   are not expanded; the camera keeps its own region of the visible-cluster buffer (culling of all
   cameras happens before any of them renders).
3. `BeforeRendering` global Custom Pass `VG.RasterVisBuffer`: one `DrawProceduralIndirect`
   (128 triangles × 3 vertices per instance, one instance per visible cluster) with vertex pulling
   straight from the page pool → `R32G32_UInt` visibility buffer `(clusterIndex << 7 | triangle) + 1,
   depth bits` + HDRP's depth buffer. Double-sided bins are rasterised in a second `Cull Off` draw.
4. `VG.Classify`: 8×8 tiles, unique material bins per tile, per-bin tile lists + procedural
   indirect args.
5. Material resolve = BRG `ProceduralIndirect` draw per bin inside HDRP's own **GBuffer pass**,
   using a runtime twin of the source material with `Hidden/VGeo/LitResolve` (HDRP Lit surface
   code, custom vertex/pixel entry points): the vertex stage emits the bin's tiles, the pixel stage
   reconstructs position, barycentrics, tangent frame, UV0/UV1 and vertex colour from the visibility
   buffer, runs HDRP Lit's `GetSurfaceAndBuiltinData` and writes GBuffer + stencil + `SV_Depth`
   (equal to the rasterised depth, so `LEqual` keeps regular opaques in front of VG correct).
6. Bins whose material is not resolve-capable (non-Lit shaders, alpha test, transparency,
   displacement/tessellation, depth offset) stay on the expansion path in the same camera view.

**Risks**

* Texture LOD at triangle edges: Lit samples with implicit derivatives. Mitigation: pixels of other
  triangles compute their own triangle (continuous UVs), empty pixels borrow a quad neighbour's
  triangle and extrapolate it along their own view ray, so 2×2 quads never mix garbage.
* SRP-batcher/BRG compatibility of the twin shader: no per-material VG constants (the tile list
  carries the bin index).
* `shader_feature` variants of runtime-created twin materials are not known to the build (editor
  only for M3; build-time variant collection is an M10 item).
* Non-indexed vertex pulling runs 3 vertex invocations per triangle; measure against expansion.

**Risks hit and fixed during bring-up**

* **`SV_VertexID` does not include `startVertex` for BRG procedural indirect draws on D3D12.**
  The first version addressed each bin's tile range through `startVertex`; every bin then read the
  start of the tile list (whole groups of distant rocks missing, 8×8 holes at silhouettes).
  Bisected by reversing the bin order. The bin is now the draw's BRG `visibleOffset`
  (`GetDOTSIndirectVisibleIndex()`), portable across APIs.
* **Camera capability at cull time.** `HDCamera.GetOrCreate` returns the render-loop history
  channel; render requests (and a camera's first frame) use a different or not-yet-updated
  HDCamera, which reported forward rendering. The custom pass now records each camera's
  capability from the `HDCamera` HDRP passes to it; the next frame's culling uses it. The render
  test asserts that the visibility pass really ran.
* **Double-sided materials were cone-culled** (M2 bug on the expansion path too): cone culling is
  now skipped for bins with `VG_BIN_DOUBLE_SIDED`.

**Results** — same benchmark as M2 (`M2_Bench`, 400 rocks, 312.9 M source triangles,
1920×1080, 4 cascades, Play Mode, 300 frames, medians):

| Pixel error | Path | GPU frame | VG cull (all views) | VG raster | Classify | HDRP GBuffer | Camera triangles |
|---|---|---|---|---|---|---|---|
| 1 px | M2 expansion | 4.44 ms | 0.75 ms (incl. expansion) | – | – | 0.41 ms | 1.69 M |
| 1 px | **M3 visibility buffer** | **4.43 ms** | 0.54 ms | 0.52 ms | 0.11 ms | **0.23 ms** | 1.69 M |
| 0.3 px | M2 expansion | *broken*: index arena overflow (24 M indices), camera **and shadows** draw nothing | 0.81 ms | – | – | – | 9.33 M |
| 0.3 px | **M3 visibility buffer** | **7.10 ms** | 0.94 ms | 2.81 ms | 0.11 ms | **0.25 ms** | 9.33 M, no overflow |

* Material cost no longer depends on triangle count or overdraw: the GBuffer resolve is 0.23–0.25 ms
  for 1.7 M and 9.3 M triangles alike (7 180 tiles, 2 materials).
* The camera no longer uses the expansion arena (48 B per visible vertex); at 0.3 px the camera
  cut alone would need more than the 24 M-index arena.
* Hardware raster of micro-triangles is now the bottleneck (2.81 ms for 9.3 M mostly sub-pixel
  triangles, 31 M vertex invocations). The M5 software rasteriser targets exactly this case.
  Header loads in the raster vertex shader were already minimal (reducing them changed nothing).
* Memory added: 4 camera regions of the visible-cluster buffer (4 × 4 MB), visibility buffer
  8 B/pixel (16.6 MB at 1080p), tile list (1 MB at 1080p).

**Image comparison** (visibility buffer vs expansion, same frame, TAA on unless noted):

| Case | max \|diff\| on VG pixels | pixels > 32/255 |
|---|---|---|
| Close-up, untextured Lit | 5/255 (TAA noise level) | 0 |
| Close-up, HDRP Lit with base/normal/mask maps, 6× tiling | 39/255 | 9 of 921 600 (silhouette pixels) |
| Render test, TAA off, 640×360 (`VisibilityBuffer_MatchesExpansion`) | mean 1.1/255 | 0 above 24/255 |

In the wide view the ground next to rocks is darker with the visibility buffer: VG depth now
exists before HDRP's depth prepass, so screen-space AO sees the rocks (on the expansion path it did
not). This is a fix, not a regression.

**Tests**: 9/9 EditMode tests pass (M1 builder tests, `ResolveCapability_FollowsMaterialFeatures`,
`VisibilityBuffer_MatchesExpansion`).

**Open items**

* Resolve twins are created at runtime; `shader_feature` variants they need must be collected for
  player builds (M10: build-time variant collection). Works in the editor today.
* Only HDRP/Lit is resolved; Shader Graph, LayeredLit, alpha-tested and forward-only materials use
  expansion (a VG Shader Graph target is future work). Forward, MSAA and XR cameras use expansion.
* Planar/triplanar *object-space* mapping and lightmaps: the resolve runs with an identity object
  matrix, the same limitation as expansion.
* Raster cost for micro-triangles (M5), occlusion culling (M4).
* Debug switch for the resolve: global int `_VgResolveDebug` (bit0: no per-pixel rejection, bit1:
  colour by tile).

---

## M4 — two-phase HZB occlusion culling

**Plan** (visibility-buffer cameras; the classic Nanite scheme mapped onto the M3 frame):

1. **Phase 1** (BRG culling callback): instances, BVH nodes and clusters are tested against the
   camera's **previous-frame HZB** with the previous view-projection. Occluded items are not
   dropped: they are appended to per-camera *deferred* lists (instances, nodes, clusters).
2. `VG.RasterVisBuffer` rasterises phase-1 clusters, then `VG.BuildHZB` builds an HZB from that
   depth (current frame, VG only).
3. **Phase 2** (same custom pass): the deferred items are re-tested against the **current HZB**;
   survivors continue traversal / cluster culling and are rasterised into the same visibility
   buffer. Anything occluded in phase 2 is hidden by geometry that really is on screen this frame,
   so the result is exact — no popping, no one-frame lag.
4. At `AfterOpaqueDepthAndNormal` (after HDRP's GBuffer: VG **and regular meshes**) the final HZB
   is built into the camera's history for the next frame's phase 1, so walls made of ordinary
   MeshRenderers occlude VG.
5. HZB: min-depth (reversed Z) pyramid in a structured buffer, power-of-two padded so texel `t`
   of level `L` covers exactly pixels `[t·2^(L+1), (t+1)·2^(L+1))`; texels outside the screen hold
   the far value (never occlude). Test: screen rect of the bounds (8 AABB corners), expanded by one
   pixel for TAA jitter, level with ≤ 2×2 texels, nearest depth vs farthest HZB depth.

**Scope / rules**: only instances whose material bins are all resolve-capable are occlusion
tested (the others would need a phase-2 expansion); shadow views and expansion cameras are not
occlusion culled in M4. List overflow never loses geometry: an item that cannot be deferred is
treated as visible.

**Risks**: matrix/viewport conventions between the HZB and the test (y flip, reversed Z) — an
error here removes visible geometry, so the acceptance test is *image equality* with occlusion on
vs off, plus a non-zero culled count in an occluded setup.

**Risk found during bring-up**

* **Regular meshes in phase 2.** The first version rasterised only VG before building the phase-2
  HZB. Everything hidden by the ground or a MeshRenderer wall was then deferred in phase 1 and
  brought back in phase 2 (13 474 of 109 658 deferred clusters in the test scene), so a wall saved
  nothing. Fix: `VG.OccluderDepth` draws the DepthOnly / DepthForwardOnly passes of regular opaque
  renderers into the camera depth before the VG raster (`occlusionFromMeshRenderers`, 0.02 ms here;
  HDRP's own depth prepass later writes the same depth again). Phase 2 now recovers 0 clusters for
  a static camera.

**Results** — 1920×1080, 1 px error, Play Mode, 300 frames, medians.

`M4_Occlusion` (new, `AgentScripts/M4Scene.cs`): 1 600 VG rocks (40×40, 3 m spacing) seen from
1.6 m above the ground, plus a 24 m MeshRenderer wall covering the left half of the view:

| | GPU frame | Camera clusters / triangles | VG raster | Cull (all views) | HZB (2 builds) | Phase 2 | Occluder depth |
|---|---|---|---|---|---|---|---|
| Occlusion off | 8.77 ms | 76 464 / 8.73 M | 2.65 ms | 1.87 ms | – | – | – |
| **Occlusion on** | **6.44 ms** | **14 260 / 1.68 M** | **0.51 ms** | 1.49 ms | 0.16 ms | 0.05 ms | 0.02 ms |

Phase 1 deferred 741 instances, 5 nodes and 39 759 clusters; the camera rasterises 81 % fewer
triangles. (Shadow cascades are not occlusion-culled yet and dominate the remaining cull time.)

`M2_Bench` (open field, little occlusion): 4.41 → 4.57 ms. The overhead of the scheme is
0.16 ms (two HZB builds 0.13 ms, phase 2 0.03 ms, occluder depth 0.02 ms) for 704 culled clusters.

**Moving camera** (`AgentScripts/Fly.cs`, 240 frames strafing and turning through M4_Occlusion):
phase 2 recovered work in 234 of 240 frames (mean 5 370 clusters, max 57 188 on a fast turn).

**Correctness** (EditMode, `OcclusionTests`, TAA and dithering off): image with occlusion vs
without equals HDRP's frame-to-frame noise floor —
* moving camera (hidden pose → revealing pose): 223 items deferred, 216 recovered by phase 2,
  mean |diff| 1.086/255 vs noise floor 1.075/255, 0 pixels > 24/255;
* MeshRenderer wall in front of VG, static view: 178 deferred, 0 recovered, 1.095 vs 1.090, 0 pixels > 24.

**Tests**: 11/11 EditMode tests pass.

**Open items**

* Shadow views are not occlusion-culled (M6: per-cascade HZB / virtual shadow maps).
* Instances with non-resolve materials are never deferred (they would need a phase-2 expansion).
* The HZB is built with one dispatch per level (11 at 1080p, twice per frame); a single-pass
  downsampler would cut most of the 0.13 ms.
* Node-level culling is weak for this content (BVH node spheres are large, clusters carry the
  culling); per-group bounds tests are a possible refinement.

---

## M5 — software rasteriser

**Plan**

1. **Classification** in the cluster pass (visibility-buffer cameras, resolve bins): a cluster whose
   projected bounding-sphere diameter is below `swRasterThreshold` pixels (default 32) and that is
   entirely in front of the near plane goes to the software list; the rest stays hardware.
2. **Raster lists.** Visible records of visibility-buffer views are now stored sequentially and
   referenced by three index lists per camera region: HW single-sided, HW double-sided, SW. The
   hardware raster draws read their list; phase 2 (M4) appends to the same lists.
3. **`VG.RasterSW`** (`VgSwRaster.compute`, DXC, SM 6.6 `int64bufferatomics`): one thread group
   per SW cluster, vertices transformed once into group-shared memory, one thread per triangle,
   8.8 fixed-point edge functions (int64), inclusive coverage, `InterlockedMax` of
   `(depth << 32 | visibility id)` into a 64-bit per-pixel buffer. Same matrices as the hardware
   raster (HDRP's jittered camera-relative view-projection).
4. **`VG.MergeSW`**: full-screen pass writing SW pixels into the visibility buffer and the depth
   buffer with `SV_Depth` and a normal depth test, so HW and SW (and regular meshes) resolve by
   depth. Runs after each phase so the phase-2 HZB includes SW depth.
5. Fallback: no DXC / no 64-bit buffer atomics → the SW path is disabled at runtime, everything
   stays hardware.

**Risks**: HW/SW coverage and depth differ slightly at shared cluster edges (hardware snapping vs
fixed-point edge functions) — measured with the image comparison against HW-only; DXC + HDRP
includes in a compute shader; thin triangles with large bounding boxes inside SW clusters (bounded
by the classification threshold).

**Risks hit**

* **Editor crash (GPU memory exhaustion) during bring-up.** After a script reload the C# side
  referenced a new kernel (`MergeTiles`) before the compute shader was re-imported;
  `FindKernel` threw inside the `VgWorld` constructor *after* the arena (~300 MB) and the BRG were
  allocated. The half-built world was never disposed and `GetOrCreate` retried every frame: 353
  leaked worlds later D3D12 failed a 192 MB allocation (`E_OUTOFMEMORY`) and removed the device.
  Fix: `Initialize()` separated from the constructor, any failure disposes the partial state and
  is retried after 5 s; kernels are checked with `HasKernel`; optional systems (software raster,
  HZB, classification) disable themselves instead of throwing.
* `SV_VertexID`-style portability again: software dispatch args are written by the GPU per phase
  (`VG_RasterArgs` 16/20), list offsets come from `VG_PhaseState`, nothing depends on draw
  start offsets.

**Results** — 1920×1080, Play Mode, 300 frames, medians, occlusion on.

`M2_Bench` (400 rocks):

| Pixel error | Raster | GPU frame | HW raster | SW raster | SW merge | Camera triangles |
|---|---|---|---|---|---|---|
| 1 px | hardware only | 4.62 ms | 0.50 ms | – | – | 1.63 M |
| 1 px | **hardware + software** | **4.51 ms** | 0.02 ms | 0.31 ms | 0.06 ms | 1.63 M (13 941 of 14 271 clusters SW) |
| 0.3 px | hardware only | 6.65 ms | 2.25 ms | – | – | 7.48 M |
| 0.3 px | **hardware + software** | **5.31 ms** | 0.01 ms | 0.83 ms | 0.06 ms | 7.48 M (64 291 of 64 392 clusters SW) |

At 0.3 px the raster cost drops from 2.25 ms to 0.90 ms (2.5×); the frame from 6.65 to 5.31 ms.

`M4_Occlusion` (close-up rocks, larger triangles), 1 px: hardware only 0.51 ms raster / 6.50 ms
frame; hybrid (threshold 32 px) 0.16 + 0.34 + 0.08 = 0.58 ms / 6.64 ms — near-camera clusters with
few-pixel triangles are not cheaper in software. At 0.3 px: 2.20 ms → 1.33 ms, frame 8.50 → 7.62 ms.
Thresholds 64/128 px were slower (large triangles in software), 16 px equal to 32 px; default 32.

* The tile-restricted merge costs 0.03–0.08 ms (full-screen version: 0.13 ms).
* Incremental edge functions and a read-before-atomic did not change the software raster time
  measurably: per-cluster setup (bit-packed vertex decode, header loads) dominates, not the
  pixel loop — next step would be decoding each vertex once for both HW and SW paths.

**Correctness** (EditMode `SoftwareRaster_MatchesHardware`, threshold 256 px, TAA and dithering
off): 447 software clusters, mean |diff| 1.085/255 vs noise floor 1.090/255, 0 of 230 400 pixels
above 24/255. Game view (M2_Bench, TAA on): 0 pixels above 32/255, 3 above 8/255.

**Tests**: 12/12 EditMode tests pass.

**Open items**

* Software raster only for visibility-buffer cameras; shadow views stay hardware/expansion (M6).
* No near-plane clipping in software: clusters closer than 2× the near plane stay hardware.
* At 0.3 px the M4 scene defers more clusters than `occlusionListCapacity` (165 347 > 131 072):
  the overflow is rendered (correct, but unculled); the capacity should scale with the view.
* Alpha-tested / programmable raster materials still use expansion (a VG material raster would
  also need a software path).

---

## M6 — virtual geometry shadows

**Plan**

1. **Vertex-pulled shadow raster instead of expansion.** Shadow splits (cascades, spot, point
   faces) currently expand every visible cluster into the arena (48 B per vertex) and draw it with
   the material's ShadowCaster pass. Bins whose ShadowCaster outputs plain geometry depth (HDRP/Lit
   without alpha test, displacement, tessellation or depth offset) get a new bin flag
   `VG_BIN_SHADOW`; their visible clusters are copied as 16-byte records into a frame-wide shadow
   record buffer, and each split issues exactly two BRG `ProceduralIndirect` draws (Cull Back /
   Cull Off) with `Hidden/VGeo/ShadowRaster`, whose ShadowCaster pass pulls vertices from the
   page pool (same code as the visibility-buffer raster). HDRP keeps owning viewport, matrices,
   slope bias (`SetGlobalDepthBias`) and pancaking (`ZClip [_ZClip]`). The split's records are
   found through the draw's `visibleOffset` (`GetDOTSIndirectVisibleIndex`), as for the resolve.
2. **Receiver culling with the current frame's depth.** HDRP renders shadow maps *after* the
   `AfterOpaqueDepthAndNormal` injection point (verified in `HDRenderPipeline.RenderGraph.cs`:
   `RenderPrepass` → `BuildGPULightList` → `RenderShadows`). For cameras that ran the VGeo
   custom pass on their previous frame, shadow splits are not culled in the BRG callback any more;
   the callback only emits the draws and zeroes their args. The culling runs in the
   AfterOpaqueDepthAndNormal pass, where the camera depth of the *current* frame exists:
   * per 16×16 camera tile: min / max depth (and sky);
   * per split: every tile's view-ray slab, cut into geometric depth chunks, is projected into the
     split's light space and splatted into a receiver pyramid (farthest receiver light depth per
     texel, hierarchical splat + push-down + max pyramid);
   * the regular instance / BVH / cluster cull then rejects anything whose nearest light depth is
     behind every receiver in its light-space footprint (the M4 HZB test with a different pyramid).
   Conservative by construction: the slab covers the whole view ray from the near plane to the
   opaque depth ("visible volume" mode), so transparent receivers and volumetric fog keep their
   shadows; a "visible surfaces" mode (only the opaque depth range) is offered for scenes without
   them. Footprints are dilated for PCF/PCSS filtering and normal bias.
3. **Fallbacks.** Cameras that have not run the pass yet (first frame, reflection probes, custom
   passes disabled) keep the immediate BRG-time culling of M2 (with the vertex-pulled raster).
   Lights with cached shadow maps (update mode other than every frame) are never receiver-culled.
   A deferred split whose pass did not run is detected at the end of the frame and the camera
   falls back to immediate culling.
4. **Measure** shadow GPU time (`RenderShadowMaps`, `VG.CullView`, `VG.ShadowReceivers`) and shadow
   triangles on `M2_Bench` and `M4_Occlusion`: expansion vs vertex-pulled vs + receiver culling.

**Risks**: BRG callback order (a light's splits must follow its camera's culling, needed to find
the owning camera); a light's `viewID` must resolve to the `Light` (cached-shadow detection);
HDRP cascade blending / PCSS kernels reading texels outside the receiver footprint (dilation);
TAA jitter between the depth buffer and the reconstructing matrix (dilation); long view-ray slabs
projecting to large light-space rectangles (depth chunks, hierarchical splat); per-light cost with
many shadowed punctual lights (one splat per split, measured).

**Risks hit**

* **Vertex pulling without vertex reuse is slow in the shadow pass.** The first version drew
  `clusters × 384` vertices (3 decodes per triangle, like the visibility-buffer raster): expansion
  disappeared from `VG.CullView` (1.54 → 0.76 ms) but `RenderShadowMaps` went 0.92 → 2.28 ms and
  the frame got slower (6.47 → 7.09 ms). Fixed by writing only indices (`record << 7 | vertex`,
  12 B per triangle) and drawing them indexed: the post-transform cache shares vertices.
* **Receiver pyramid cost was dominated by long view rays.** One splat per 16 px tile and depth
  chunk from the near plane cost 0.59 ms for 4 cascades; the telescoped 256/64/16 px node hierarchy
  plus batching all splits in one set of dispatches brought it to 0.11–0.14 ms.
* **The expansion baseline overflows the arena in `M4_Occlusion`** (4.89 M vertices requested,
  4.19 M capacity): cascades 2 and 3 lost their vertices (degenerate triangles), so the M2 numbers below
  are, if anything, optimistic. With the shadow raster the shadow splits write 0 vertices.
  The overflow bit was set after the view's stats were written and never reported; overflow now
  also goes straight into the stats.
* Callback order and light lookup worked as assumed (`LastShadowDecision`: "Shadow split 3 of Main
  Camera: receiver culling").

**Results** — 1920×1080, Play Mode, 300 frames, medians, visibility buffer + occlusion + software
raster on, 1 px, default shadow settings (4 cascades, `shadowTexelError` 2).

`M4_Occlusion` (1 600 rocks, a MeshRenderer wall hides the left half):

| Shadow path | GPU frame | VG.CullView | VG.ShadowReceivers | RenderShadowMaps | Shadow triangles |
|---|---|---|---|---|---|
| M2 expansion | 6.51 ms | 1.55 ms | – | 0.93 ms | 7.13 M |
| **M6 shadow raster** | **6.21 ms** | 1.19 ms | – | 0.99 ms | 7.13 M |
| **M6 + receivers (visible volume, default)** | **5.89 ms** | 1.00 ms | 0.14 ms | 0.70 ms | 5.06 M |
| M6 + receivers (visible surfaces) | 5.21 ms | 0.71 ms | 0.12 ms | 0.33 ms | 2.58 M |

`M2_Bench` (400 rocks in an open field, nothing hidden): expansion 4.47 ms, shadow raster 4.40 ms,
+ receivers 4.54 / 4.53 ms — receiver culling finds almost nothing to cull and costs ~0.11 ms.

* Arena: shadow splits write 0 vertices instead of 4.9 M (≈ 235 MB of 48-byte vertices per frame).
* Receiver culling per split (M4, visible volume): 2 836 / 1 454 / 625 / 17 items culled in
  cascades 0–3; visible-surfaces mode 4 654 / 2 258 / 1 573 / 1 337.

**Correctness** (EditMode, TAA and dithering off): `ShadowRaster_MatchesExpansion` mean |diff|
1.144/255 vs noise floor 1.132, 0 pixels > 24, 15 534 pixels are shadowed by VG;
`ReceiverCulling_IsConservative_AndCulls` (casters behind a wall with hidden shadows): visible
volume culls 314 items, visible surfaces 1 432, both at the noise floor, 0 pixels > 24. Game view
(TAA on): M2 vs M6 + receivers max difference 6/255.

**Tests**: 14/14 EditMode tests pass.

**Open items**

* No shadow-space occlusion (casters hidden behind other casters from the light) and no software
  raster for shadow maps: the atlas belongs to HDRP; a merge draw with `SV_Depth` inside the shadow
  pass would need the split's atlas viewport (candidate for later, together with virtual shadow maps).
* Visible-volume receiver culling is loose for grazing view rays (light-space bounding rectangles
  of long view-ray slabs); in open scenes it costs ~0.1 ms for no gain. An automatic back-off when
  nothing is culled would remove that cost.
* The shadow margin assumes `shadowResolution` (default 2048) for texel-based dilation; lights with
  much lower resolution need a larger `shadowReceiverMarginTexels`.
* Debug views force expansion for the camera; in `M4_Occlusion` at 1 px the camera alone exceeds
  the default arena, so the debug view shows nothing unless the arena is enlarged (the debug view
  should move to the visibility-buffer path, M10).

---

## M7 — streaming + compression

**Plan**

*Compression* (GPU page format v2; random access and decode cost kept, measured on the 1.3M rock
before deciding):

1. Cluster header 112 → 64 bytes: the float AABB is dropped (derivable from the quantised ranges),
   counts / bit widths / offsets are repacked, the uv1 minimum moves into the cluster's data block
   (only meshes with lightmap UVs pay for it).
2. Indices: cluster vertices renumbered in Cuthill–McKee order, every triangle rotated so its
   smallest index comes first (winding kept), triangles sorted by it; per triangle
   (base − anchor, delta1, delta2) with per-cluster bit widths and a 7-bit anchor per 32
   triangles. Measured on the existing clusters: 20.9 → 13.5 bits per triangle, and decoding a
   triangle takes 2 loads instead of 3.
3. Tangents: octahedral 8 + 8 bits + sign → an 8-bit angle around the decoded normal + sign
   (17 → 9 bits). The normal's orthonormal basis takes its hemisphere from the integer octahedral
   code, so the CPU encoder and the GPU decoder always pick the same basis.
4. Deflate of the v1 page data saves only 4.4 % (the streams are already bit-packed), so the GPU
   format is stored on disk as is (no LZ stage); an entropy-coded disk format with a transcoder is
   left for later.

Target from M1: ≤ 16 B per source triangle (M1: 17–21). Expected: ~17 with tangents, ~15.5 without.

*Streaming*:

5. Builder: terminal groups (the top group and groups whose simplification got stuck) are placed
   with the coarsest levels in the root pages, so the root pages alone always form a complete
   coarse mesh; `streamDataOffset` in the header separates the resident prefix (header, tables,
   root pages) from the streamable pages.
6. Storage: imported `.vgmesh` assets keep the streamable pages in a side file of the import
   artifact, read with `AsyncReadManager` (player builds: copied to StreamingAssets by a build
   step); meshes built at runtime (tests, tools) keep them embedded (memory source).
7. GPU: page pool = packed root region + N fixed 128 KB slots (budget setting); `VG_PageOffsets`
   holds a slot address or ~0. `CullClusters` applies
   `render(C) = resident(G) ∧ ¬coarsen(G) ∧ (C is source ∨ coarsen(R) ∨ ¬resident(R))`; group items
   of non-resident groups write a request, resident ones a usage mark, both as `InterlockedMax` of
   the projected error into a per-page feedback word plus a compact list of touched pages.
8. CPU: at the end of the frame a gather kernel copies the list (page, priority) for
   `AsyncGPUReadback`. The residency manager adds missing dependencies (parents before children),
   orders by priority, starts loads up to an in-flight limit, allocates slots, evicts least-recently
   used pages without resident dependents that were not used in the last frames; when the pool is
   full of used pages, a used page gives way only to a request of at least twice its priority.
   Completed loads are committed only when their dependencies are resident; uploads are bounded
   per frame (MB setting).
9. `streaming` off = every page resident (the M6 behaviour), for A/B measurements.
10. A procedural `.vgmesh` source (rock recipe, no source mesh asset) for a scene with 64 unique
    1.3M-triangle rocks (~1 GB of pages) streamed through a 256 MB pool.

*Measure*: bytes per triangle; pool size vs total data; GPU frame and VG cull with streaming on /
off (`M2_Bench`); frames to converge after a camera cut; loads and upload MB per second on a
fly-through; image after convergence vs everything resident.

*Tests*: residency manager invariants (upward closure, pinned roots, budget) under random request
streams; v2 decode exactness (existing lossless / crack / determinism tests); rendering with
streaming converges to the all-resident image; root pages alone render without holes; the
external page file source.

**Risks**

* Feedback latency (readback 2–3 frames + load): detail appears a few frames late (coarser
  fallback, never holes).
* Thrashing when the pool is too small for the view: priority-based replacement with hysteresis,
  saturation reported.
* Buffer update ordering: a frame's records reference pool addresses only within that frame; all
  uploads and evictions happen before the frame's first culling pass.
* The artifact side-file lookup is an experimental editor API (`AssetDatabaseExperimental`);
  fallback: embedded pages.
* Tangent basis mismatch between CPU and GPU near the octahedral fold (handled by the integer
  hemisphere decision); tangent precision 1.4° per step.
* Stuck groups outside the root pages would leave holes under partial residency (the M1 residency
  test did not cover it: today the only terminal group is the top one, which sits in page 0).

**Risks hit**

* **`CullClusters` exceeded the 8 UAVs of shader model 5.0** (Unity compiles compute shaders for
  D3D12 from the same DXBC): two new feedback buffers made it 10, logged as an error at dispatch.
  The per-page words and the list now share one buffer, and `CullClusters` reads the group items
  through a read-only view (`VG_GroupItemsIn`): back to 8.
* **Artifact side files have virtual paths** (`VirtualArtifacts/Primary/<guid>.<file>`), and
  `LookupArtifact` with the importer type returned an invalid id. The editor resolves the artifact
  without the type and maps the virtual path to `Library/Artifacts/..` with
  `VirtualFileSystem.GetLocalFileSystemName`.
* **Eviction could free a parent of the page it made room for**, and a cancelled load left its
  loading children with an absent dependency (both found by the residency fuzz test): victims now
  exclude the new page's dependencies, cancellation cascades to loading dependents.
* **The load pipeline alternated frames** (staging buffers were freed by commits *after* new loads
  had been scheduled): commits now run first, 64 pages per frame steady (7.4 MB).
* **The pool never shrank** after an all-resident run (`Realloc` only grows): the pool is now
  allocated at exactly the budget.
* **Feedback readback cost ~0.06 ms per frame** (RTX 3060) independent of its size: in a steady
  state (nothing requested or loading) the gather and readback run every 4th frame.
* **Stuck groups outside the root pages** (the planned risk) are excluded by construction now:
  terminal groups are placed first; the rock builds have 0–1 stuck groups, so the case is covered
  by the ordering rule and the builder's dependency check rather than by content.

**Results — compression** (format v2; procedural rocks, native CLI without tangents, Unity assets
with tangents):

| Mesh | v1 B / source tri | **v2 B / source tri** | v2 B / stored tri |
|---|---|---|---|
| 20K, no tangents | 20.8 | **18.1** | 9.1 |
| 327K, no tangents | 19.0 | **16.35** | 8.2 |
| 1.3M, no tangents | 18.2 | **15.5** | 7.8 |
| 327K, tangents (bench asset) | 21.8 | **17.8** | 8.9 |
| 1.3M, tangents (bench asset) | 21.0 | **17.0** | 8.5 |

Bits per stored triangle (1.3M, tangents): cluster header 7.4 → 4.2, indices 20.9 → 13.5,
tangents 11.3 → 6.0; positions 20.5, normals 13.3, UVs 10.2 unchanged; total 83.5 → 67.6.
Tangent error: mean 0.35°, max 0.70° (211 684 vertices, 0 sign mismatches). Decoding a triangle:
2 loads instead of 3; geometry header: 1 `Load4` + 1 `Load2` instead of 3 `Load4`. Build time of the
1.3M rock: 574 ms (M1: 655 ms, 16 threads). Rendering v1 vs v2 (`M2_Bench`, TAA on): max
difference 7/255, mean 1.0 (noise). The ≤ 16 B target is met without tangents from ~0.5M triangles
up; with tangents v2 stays at ~17 (tangents alone are 1.5 B per source triangle).

**Results — streaming** (1920×1080, Play Mode, 300 frames, medians, 1 px, occlusion + software
raster + shadow raster + receiver culling on).

`M7_Streaming` (new, `AgentScripts/M7Scene.cs`): 64 *unique* procedural 1.3M-triangle rocks
(`.vgmesh` procedural recipes, no source meshes) along a 297 m corridor: 83.9 M source
triangles, **1 352 MB of pages** in page files, 1.7 MB of root pages.

| View | Pool | Pages resident | GPU frame |
|---|---|---|---|
| start | everything resident | 1 353 MB | 4.07 ms |
| start | 512 / 128 / 64 MB | **26.6 MB** + 1.7 MB roots | 4.10–4.13 ms |
| corridor middle | everything resident | 1 353 MB | 4.23 ms |
| corridor middle | 512 / 128 / 64 MB | **38.2 MB** + 1.7 MB roots | 4.27–4.29 ms |

The streamed frame equals the all-resident frame after convergence (max difference 6/255, mean
1.01 vs noise 0.99). Streaming overhead: 0.03–0.06 ms per frame (`M2_Bench` 4.46 → 4.49 ms,
`M4_Occlusion` 5.84 → 5.90 ms): page feedback atomics +0.01–0.02 ms in `VG.CullView`, gather
0.01 ms, readback. `M2_Bench` needs 1.3 MB of its 26.7 MB of pages (13 pages: 400 instances of two
meshes, all seen from afar), `M4_Occlusion` 8.2 MB; identical cluster and triangle counts with and
without streaming.

Fly-through (`FlyStats`, 1 200 frames along the corridor, 0.25 m per frame):

| Pool | Peak resident | Loaded in total | Max per frame | Evictions | Frames saturated | GPU frame median / p95 |
|---|---|---|---|---|---|---|
| 512 MB | 454 MB | 428 MB | 1.65 MB | 0 | 0 | 4.36 / 5.25 ms |
| 64 MB | 58 MB | 428 MB | 1.65 MB | 3 399 | 0 | 4.35 / 5.29 ms |
| 32 MB | 28 MB | 346 MB | 1.54 MB | 2 955 | 822 | 4.32 / 5.23 ms |

With 64 MB the same pages load as with 512 MB (the camera never comes back, LRU drops what is
behind it); with 32 MB the view needs more than the pool (38 MB at the corridor middle): the
nearest rocks stay a level or two coarser (no holes, no thrashing).

Camera cuts (`AgentScripts/StreamCut.cs`, jumps between z = 20 and z = 200, 6 cuts): 512 MB —
first cut 9 frames (30 MB uploaded, 48 ms), later cuts 3 frames (both views stay resident); 64 MB —
7 frames per cut (83 pages evicted and reloaded); 32 MB — 13 frames per cut (saturated). Max GPU
frame during convergence 5.6 ms. Loading runs at 64 pages (7.4 MB) per frame, reads from the page
file complete within one frame.

**Tests**: 18/18 EditMode tests pass. New: `Compression_V2_SizeIndicesAndTangents`,
`Residency_KeepsInvariants_UnderRandomFeedback` (2 × 13 pages, 6 slots, 600 frames of random
feedback, commits and failed reads: invariants after every step, 24 crack-free CPU cuts of the
resident sets), `Streaming_ConvergesToAllResident_RootsHaveNoHoles_SmallPoolSettles` (converges in 4
frames to the all-resident image at the noise floor; root pages alone differ from it in 0.7 % of
the pixels by more than 48/255 — coarse silhouettes, no holes; a 3-slot pool saturates and stops
evicting), `PageFile_MatchesEmbeddedBuild_AndStreamsFromDisk` (prefix + page file = the embedded
build, byte for byte; pages streamed from the artifact file). The render rig keeps every page
resident unless a test enables streaming.

**Open items**

* No entropy-coded disk format: pages on disk are the GPU format (deflate would save 4 %). A
  byte-oriented disk encoding with a transcoder at load time would be the next step for disk size.
* Player builds: page files are copied to StreamingAssets by a build step (not exercised in a
  player build yet); Android (StreamingAssets inside the APK) is not handled.
* Streaming works per page, never below a group; no prefetch (a camera cut shows coarser detail for
  3–13 frames), no priority boost for pages near the camera's motion.
* Registering or removing meshes rebuilds the pool and drops every streamed page.
* Tangents are the largest remaining cost per vertex after positions and normals; implicit
  tangents (from UV derivatives in the resolve) would bring tangent meshes under 16 B.
* `CullClusters` is at the 8-UAV limit of shader model 5.0: new outputs need a merged buffer.

---

## M8 — terrain

**Plan**

*Structure: a quadtree of VG meshes (HLOD) over the heightfield, crack-free by construction.*

1. **Leaves**: the heightmap is split into tiles of `tileQuads` × `tileQuads` quads (default 256,
   131K triangles). A leaf is the tile's grid mesh (Unity's quad diagonal, hole quads removed,
   normals from central differences of the heightmap) built by the regular native builder into a
   full cluster DAG with pages and streaming.
2. **Internal nodes** cover 2 × 2 children. A node's source mesh is the union of its children's
   *root clusters* (the always-resident terminal groups: a complete coarse version of each child),
   so the node's level 0 is exactly what the children show at their coarsest; the node's own DAG
   coarsens further. Nodes up to a single root cover the whole terrain.
3. **No cracks between tiles**: every node locks its outer border vertices at full resolution in
   every simplification step (new per-vertex lock input of the builder), so any two neighbours —
   at any HLOD level and any DAG cut — share identical border vertices. All nodes of a terrain use
   the same local space, instance transform and quantisation grid (explicit
   `positionPrecision`), so shared vertices are bit-identical after the transform. Cost: a node
   never gets coarser than its border; the HLOD keeps that bounded (the border of a node grows
   with its size, its area with the square).
4. **Instance-level switch (GPU, per view)**: each node has a switch record (world sphere, error)
   that dominates the refined-group bounds of its children's root clusters and is monotonic up the
   tree. `CullInstances` draws node N iff `¬coarsen(switch(parent)) ∧ coarsen(switch(N))`
   (leaves: always coarse enough; root: no parent). A child tests its parent's record, the very
   same values the parent tests for itself, so the two decisions are exact complements: at least
   one node per path is drawn (never a hole) and, thanks to monotonicity, exactly one. When a node
   takes over from its children they would have been showing exactly their roots, i.e. the node's
   level 0: no popping at the switch. Works for camera, shadow and phase-2 culling alike.
5. **Import**: `.vgterrain` sidecar (TerrainData GUID + settings), ScriptedImporter →
   `VirtualGeometryTerrainData` (node table: rect, parent, switch record) + one
   `VirtualGeometryMesh` sub-asset and page file per node (M7 page files, streamed). Converter menu
   on a Terrain: creates the sidecar, adds `VirtualGeometryTerrain`, stops Unity drawing the
   heightmap; trees, details and `TerrainCollider` stay Unity's. One-click revert.
6. **Material**: `Hidden/VGeo/TerrainLitResolve` — HDRP TerrainLit's own splat blending
   (`TerrainLit_Splatmap.hlsl`: 4/8 layers, height or density blend, normal and mask maps,
   per-layer remaps) in the visibility-buffer resolve; UVs come from the position (no UV storage),
   shading normals per pixel from the terrain heightmap (LOD-independent shading, as Unity's
   instanced per-pixel normals); holes are removed geometry. HDRP/TerrainLit itself has no DOTS
   instancing variant and keeps its layer properties outside `UnityPerMaterial`, so it cannot be
   drawn through BRG: views without the visibility buffer and the ShadowCaster path use a
   generated HDRP/Lit fallback with a baked base map (composited albedo); shadows use the M6
   vertex-pulled shadow raster.
7. **Runtime edits**: `VirtualGeometryTerrain.ModifyHeights(rect, …)` (+ a crater helper) → the
   affected leaves and their ancestors are rebuilt on a worker thread by the native builder; the
   new meshes replace the old ones in place, in the same frame as `TerrainData.SetHeights`
   (collider, heightmap texture used for normals), so geometry, shading and physics agree.
   Needs (a) the native builder callable outside the editor importer (editor: shadow copy; Windows
   players: DLL copied next to the player by the build step), (b) **incremental mesh
   registration** in `VgWorld`: range allocators for the group/node/page tables and the pool's
   root region, page ranges added/removed in `VgPageResidency`, so replacing one mesh keeps every
   other page resident (also removes the M7 open item "registering meshes drops every streamed
   page").

*Measure* (1920×1080, Play Mode, 300 frames, medians): new scene `M8_Terrain` — 4097² heightmap
(4 × 4 km, procedural ridged fBm + erosion-like channels, 4 terrain layers from the HDRP sample
textures, a few hole areas), Unity Terrain (HDRP/TerrainLit, draw instanced, pixel error 1 and the
default 5) vs VG terrain at 1 px: GPU frame and terrain passes, triangles, draw calls, CPU main
thread, memory (heightmap + control maps vs resident pages), import time, crack check, edit latency
(crater → rebuilt on screen) and frame time during edits; views: ground level, hill top, flight.
Media: side-by-side video Unity Terrain | VGeo with a stats panel on each half.

*Tests*: HLOD switch monotonicity and exact complementarity; CPU crack check (random views: HLOD
selection + every visible node's DAG cut, the union is watertight — every interior edge shared by
exactly two triangles); render comparison VG terrain at 1 px vs all-leaves-at-level-0 (noise
floor, no background through the terrain); edit = full rebuild of the edited heightmap (same
blobs); incremental replace keeps other meshes' pages resident; build determinism.

**Risks**

* Locked full-resolution borders leave long thin triangles at distance and cap how coarse a node
  gets; HLOD bounds the total, but the triangle count far away is higher than a single-mesh DAG's.
* Simplification with locked outer borders gets stuck earlier (more terminal groups, larger root
  pages per node).
* Build time / memory for 33.5M source triangles (256 leaves + 85 internal nodes); leaves build in
  parallel.
* The terrain surface code is HDRP's (`TerrainLit_Splatmap.hlsl`) but the surface-data function is
  ours: an HDRP update can change the contract.
* Shading normals come from the full-resolution heightmap while silhouettes follow the LOD (as
  with Unity's per-pixel normals); lightmaps on VG terrain are not supported (probes / APV only).
* Runtime edits need the native builder at runtime (Windows x64 only for now); edit latency is the
  rebuild time of a leaf plus its ancestors (~0.1–0.3 s expected).
* Incremental registration: buffer growth and root-region fragmentation — fallback to a full
  rebuild when the root region is full.

**Results** (1920×1080, Play Mode, 300 frames, medians, RTX 3060, TAA on; VG at 1 px with occlusion,
software raster, shadow raster and receiver culling; Unity Terrain: HDRP/TerrainLit, draw
instanced, pixel error 1 and the default 5).

What changed against the plan:

* **Internal nodes are built from a uniform-error cut of their children, not from their roots.**
  With locked borders the children's roots are far coarser inside than on the border (a root
  node switched at ~124 m of error). The node's source is the cut of its children at the
  threshold that leaves ~1/`hlodReduction` (4) of their triangles (binary search on the error);
  the cut's max error is passed to the builder as the new `sourceError` setting (level-0 clusters
  get it as their bound) and becomes the node's switch error. The children switch to the node
  exactly when they would show that cut — no popping, monotonic by construction.
* **Border fins.** A locked border keeps every border vertex, so where one side of a border
  collapses its interior, three consecutive border vertices can form a legitimate vertical
  "fin" triangle. The crack criterion is therefore *every edge used an even number of times*
  (except the terrain outline and hole outlines); identical fin pairs of two children cancel in
  the parent's source.
* **x/z quantised to the sample grid.** `MeshHeader.positionPrecisionXZ` + flag
  `UNVG_MESH_XZ_PRECISION` (no version bump): heightfield x/z are multiples of the sample
  spacing, so they are stored with the grid's step (2^0 for 1 m spacing) instead of the height's
  precision: 573 → **458 MB** for `M8_Terrain` (−20 %). Terrain meshes store no UVs: the resolve
  derives them from x/z (`VG_MESH_UV_FROM_XZ`).
* **Runtime edits** apply `TerrainData.SetHeights` the frame *after* the swap is ready (heights,
  collider and the heightmap texture used for normals change together with the geometry) and
  rebind the heightmap texture (SetHeights replaces it).
* **HDRP's `UnityPerMaterial` differs between the 4- and 8-layer variants**
  (`UNITY_TERRAIN_CB_VARS` grows with `_TERRAIN_8_LAYERS`); an SRP-batched visibility-buffer
  resolve reading one variant's layout with the other's data showed stretched layers. Both terrain
  shaders now declare all 8 layers' properties in every variant.

**Build and data**

| Terrain | Heightmap | Nodes | Source tris | VG data (pages) | Root pages | Build (16 threads) |
|---|---|---|---|---|---|---|
| `M8_Small` | 1025², 1 km | 21 | 2.1 M | 29 MB | — | 1.5 s |
| `M8_Terrain` | 4097², 4 × 4 km, 4 layers | 341 | 33.6 M (88.8 M stored over all levels) | **458 MB** (14.3 B / src tri) | 10.3 MB | 17.1 s |
| `M8_TerrainGrid` | 3 × 3 × 4097², 12 × 12 km, 8 layers | 3 069 | 302 M | 4 116 MB | 93 MB | 146 s |

Unity's heights alone for 4097² are 33.5 MB (plus control maps); VG data is ~14× the heights on
disk but streams: 16–37 MB of pages resident in every view below.

**GPU frame, `M8_Terrain`** (single 4 × 4 km terrain)

| View | Unity 1 px | Unity 5 px | VGeo 1 px | VGeo triangles | Resident pages |
|---|---|---|---|---|---|
| overview (420 m up) | 3.32 ms | 2.86 ms | 4.11 ms | 773 K | 23 MB |
| valley (6 m up) | 3.44 ms | 3.05 ms | 4.27 ms | 464 K | 16 MB |
| ridge (60 m up) | 3.32 ms | 2.95 ms | 4.18 ms | 564 K | 19 MB |

**GPU frame, `M8_TerrainGrid`** (9 connected terrains, 8 layers)

| View | Unity 1 px | Unity 5 px | VGeo 1 px | VGeo triangles | Resident pages |
|---|---|---|---|---|---|
| overview (900 m up) | 3.58 ms | 2.98 ms | 4.68 ms | 1.9 M | 37 MB |
| low (8 m up) | 3.80 ms | 3.31 ms | 4.57 ms | 302 K | 34 MB |
| over a seam (250 m up) | 3.97 ms | 3.37 ms | 4.65 ms | 403 K | 34 MB |

Breakdown (valley): `VG.CullView` 0.38, `RasterVisBuffer` 0.16, `BuildHZB` 0.16, `RasterSW` 0.11,
`Classify` 0.13, `ShadowReceivers` 0.10 ms; GBuffer (resolve with TerrainLit splat) 0.37 ms vs
Unity's terrain GBuffer 0.48 ms. **On a pure heightfield VG is 0.7–1.1 ms slower than Unity
Terrain**: the fixed cost of the VG pipeline (cull, HZB, classify, two rasterisers, receivers,
~1.1 ms) is not paid back when the only geometry is a terrain Unity already renders with a cheap
GPU-instanced quadtree. What scales is different: 1 → 9 terrains (33.6 M → 302 M source
triangles) costs VG +0.4–0.5 ms, Unity +0.3–0.5 ms at 1 px. Fly-through
(`04_flight_unity_vs_unanite.mp4`): Unity 3.23 ms (p95 4.24), VG 4.08 ms (p95 5.09); draw calls 64
vs 31.

**Cracks**: 24 random views over `M8_Small`, HLOD levels 0–3, 3.49 M triangles of selected cuts —
0 odd edges (watertight); visually none at tile or terrain seams (grid: auto-connected neighbours
built independently share bit-identical border vertices).

**Runtime edits** (`M8_Terrain`, crater r = 25 m, depth 8 m, 16 threads, editor): 5 nodes rebuilt
(1 leaf + 4 ancestors), worker build ~750 ms, edit → swap median **786 ms**; main thread: swap
0.1–2 ms, Unity's `TerrainData.SetHeights` 34–48 ms (collider + LOD data, Unity's cost). The first
edit copies the heights once (+205 ms). A rebuilt set is byte-identical to a full rebuild of the edited
heightmap.

**Tests**: 23/23 EditMode tests pass. New (`TerrainTests`):
`Hlod_SwitchesAreMonotonic_AndExactlyOneNodePerPath`, `Cuts_AreWatertight_AcrossTilesAndLevels`,
`Edit_RebuildsAffectedNodes_ExactlyLikeAFullRebuild` (8 of 85 nodes, identical blobs),
`Render_CoarseCutMatchesFullDetail_AndEditsSwapIn` (1 px cut vs all leaves at level 0: 2 pixels
> 48/255; an edit swapped in at runtime matches a terrain built from the edited heights, 0 pixels
> 24/255), `Registry_ReplacingAMesh_KeepsOtherPagesResident` (no full rebuild, other pages stay).

**Open items**

* VG terrain is slower than Unity Terrain on a scene that is only terrain (~0.8 ms of fixed VG
  cost); it pays off only when VG meshes share the frame (the fixed cost is paid once).
* Edit latency ~0.8 s on a 4 km terrain (upper HLOD levels dominate); a cheaper path would
  rebuild leaves immediately and upper levels lazily, or cap the HLOD depth.
* Data is 14 B per source triangle (~14× Unity's heights); a heightfield-specific page format
  (heights only, implicit x/z) would be far smaller.
* Runtime edits in players are untested (DLL copy step exists, Windows x64 only).
* No lightmaps on VG terrain (probes / APV only); no runtime virtual texture; views without the
  visibility buffer use the baked base map fallback (HDRP/Lit), not the full splat.
* Trees, details and the collider stay Unity's.

**Follow-up (after the M8 commit)**

*Where the terrain frame goes* (`M8_Terrain`, valley / overview, VGeo at 1 px): 5 px instead of
1 px saves only 0.1–0.2 ms although it draws 3–4× fewer triangles — the gap to Unity Terrain is the
fixed cost of the pipeline, not geometry. Per feature: HZB occlusion 0.16 ms (culls almost nothing
on a heightfield), software raster 0.13 ms, receiver culling 0.11 ms, classification 0.12 ms,
`CullView` 0.28–0.38 ms (camera + 4 cascades, ~16 small dispatches per view, traversal depth 4).

* **HZB in 3 dispatches instead of 11** (`VgHzb.compute`: 16×16 groups reduce 4 levels in
  groupshared memory): `VG.BuildHZB` 0.16 → **0.11 ms** (two builds per frame), identical
  occlusion decisions (the occlusion tests defer and recover exactly the same clusters as before).
* Classification: a fast path for single-material tiles did not change the cost (0.12–0.13 ms):
  it is two full reads of the visibility buffer + the visible-record lookup, not the uniqueness loop.
* **Resolve fix — quad derivatives across bins.** A pixel of another material (another bin) was
  evaluated with its own triangle as a quad helper; neighbouring terrains (one resolve material
  each) jump from u = 1 to u = 0 there, the implicit derivatives select the lowest mip and whole
  2×2 quads went dark: a dotted line along terrain seams. Helpers now evaluate a quad neighbour of
  the drawing bin along their own ray, as empty pixels already did (general fix: material
  boundaries of any VG mesh).
* **Terrain tiles use the hardware raster only** (runtime mesh flag `VG_MESH_HW_RASTER`): their
  small clusters of long border triangles were slower in the software raster. `M8_Terrain` valley
  4.16 → **4.01 ms**, overview 4.05 → **3.89 ms**; `M8_Japan` volcano 4.42 → 4.26 ms.
* **HLOD prefetch — fix of a visible pop.** When the camera approached a node, its children became
  drawn with only their root pages resident: for a few frames whole tiles showed their root
  clusters (fans from the locked border, visible as terrain "disappearing" in the flight video).
  A child instance whose parent would switch at half the pixel threshold is now traversed in the
  camera's phase 1 with `VG_PREFETCH_BIT` in its queue items: groups are selected and their pages
  reported to the streaming feedback, nothing is drawn (no occlusion, no deferral). Consecutive-frame
  difference over the flight: the spikes at the switches (8 858 / 8 811 changed pixels vs ~6 700 on
  neighbouring frames) are gone; the rest of the flight has no outliers that Unity Terrain does
  not have at the same frames.
* Shadows: the 4 cascades cost `VG.CullView` 0.29 ms of its 0.38 ms in the valley (~16 small
  dispatches per view, barrier-bound) and the whole VG shadow path 0.43 ms.
  ~~TODO (deferred, come back after M9)~~: done in the M9 follow-up "Terrain Sample demo"
  (`batchShadowCulling`); measured there the dispatches were not the main cost (see below).
* The render test reads crater heights from `TerrainData.GetInterpolatedHeight`. Known test issue:
  the first render test after a shader reimport fails (compute shaders compile during the test and
  the rig's render requests stop updating the target: 12 consecutive frames identical); the next
  run passes. Not a runtime issue; cause inside the editor's render request path not found.

*Terrain Sample Asset Pack scene* (`M8_Japan`, `AgentScripts/M8Scene.CreateJapan`): 3 × 3 terrains
of 4097², 12 × 12 km, 2 000 m, a Fuji-like volcano, 8 layers of the pack (snow above ~900 m, a
rock / scree band, heather, moss, meadows, black sand on the volcano), cool haze. With real
textures Unity Terrain's GBuffer is 0.69–1.14 ms vs 0.54–0.89 ms for the VG resolve:

| View | Unity 1 px | Unity 5 px | VGeo 1 px | + HW raster only | VGeo triangles |
|---|---|---|---|---|---|
| panorama (1 500 m up) | 3.63 ms | 2.89 ms | 4.55 ms | 4.49 ms | 2.0 M |
| volcano (300 m up) | 3.81 ms | 2.97 ms | 4.42 ms | 4.26 ms | 979 K |
| valley (25 m up) | 4.89 ms | 3.85 ms | 5.09 ms | **4.87 ms** | 282 K |

Flight (`Japan/flight_unity_vs_unanite.mp4`, 480 frames, prefetch + HW raster): Unity Terrain
3.87 ms (p95 4.81), VGeo 4.39 ms (p95 5.42); draw calls 178 vs 39. Unity switches to its baked
base map beyond 1 km (basemap distance) and looks blurred there; VG shades the full splat at every
distance. The panorama's 2 M triangles come from the locked full-resolution tile borders (0.61 ms of
hardware raster). Without streaming the 4 GB of this grid do not render at all (not investigated yet; likely a GPU
buffer size limit for the all-resident pool): streaming must stay on for data this size.

---

## M9 — dynamic objects, destruction, ray tracing proxies

**Plan**

*1. Moving objects with correct motion vectors.* Today moving VG instances only get camera motion
vectors (`MotionVectorGenerationMode.Camera`): TAA ghosts and motion blur ignore object motion.
* Instances keep their previous transform (`VgInstanceGpu` 144 → 192 B: `prevLocalToWorld` rows).
  `UpdateTransform` saves the old matrix the first time an instance moves in a frame; the frame
  after an instance stops moving, prev = current (one more dirty upload).
* **Visibility-buffer path**: the resolve shaders get a `LightMode = "MotionVectors"` pass drawn over
  the same classified tiles: per pixel the visible triangle is re-intersected (as in the resolve),
  the object-space point is transformed by `prevLocalToWorld` and `UNITY_MATRIX_PREV_VP`, the motion
  vector is written (HDRP encoding) with stencil bit `ObjectMotionVector` (32) so the camera-motion
  pass keeps it, depth = the visibility-buffer depth; pixels of static instances are clipped. Only
  bins that hold an instance which moved this or the previous frame get `BatchDrawCommandFlags.HasMotion`
  (HDRP's motion-vector renderer list), so a static scene pays nothing.
* **Expansion path** (non-resolve materials): the arena gets a previous-position stream (TEXCOORD4)
  written by `Expand` for moving instances, and those draws use HDRP's deformation motion path
  (`unity_MotionVectorsParams.x > 0`). If the engine flags for that path are not reachable through
  BRG metadata, expansion-path objects keep camera motion only (documented).
* CPU: the transform tracker polls `Transform.hasChanged` per dynamic renderer; measured with 1 000
  and 10 000 moving instances, moved to a `TransformAccessArray` job if it costs more than ~0.2 ms.

*2. Destruction (pre-fractured, physics driven).*
* Import option on `.vgmesh` / the importer: **Voronoi fracture** of a closed mesh into N pieces
  (sites uniform or clustered around a point): the mesh is clipped by each cell's planes one plane
  at a time, every cut closes with a cap (cut segments chained into loops, ear-clipped in the plane,
  `interior` material slot, planar UVs). Each piece is built into its own `VirtualGeometryMesh`
  (native builder, pieces in parallel) + a convex collider mesh from its coarse cut (≤ 255 faces).
* `VirtualGeometryDestructible` component: intact instance until `Break(point, impulse)`; then the
  intact instance is removed and the pieces are added as instances with `Rigidbody` +
  `MeshCollider(convex)`; they are dynamic VG renderers (motion vectors from part 1). No runtime
  build: breaking costs instance registration only.
* Requires a closed (watertight) source mesh; open meshes are rejected with a clear error.

*3. Ray tracing / GI proxies.*
* `VgProxy.Extract(mesh, targetTriangles)`: the uniform-error DAG cut with at most N triangles (binary
  search on group errors, as the terrain HLOD), decoded with positions, normals, tangents, UVs and one
  sub-mesh per material → a regular `Mesh`. Used for RT, physics colliders and GI.
* `VirtualGeometryRenderer` option *Ray tracing proxy* (triangle budget): a hidden child
  `MeshRenderer` with the proxy and the renderer's own materials (HDRP/Lit has the DXR passes),
  excluded from rasterisation and shadow maps. First choice `forceRenderingOff` (to be verified
  that HDRP's engine-side `CullInstances` still adds it to the RTAS); fallback: a dedicated layer
  or `RayTracingSettings.buildMode = Manual` with our own `CullInstances` + `AddInstance`.
* GI bake: the same proxy flagged *Contribute GI* while baking (editor only), so VG objects block and
  bounce light in baked lightmaps / probes of other objects.

*Measure* (1920×1080, 300 frames, medians): moving-object scene (orbiting 1.3M rocks, TAA, motion
blur) VG vs MeshRenderer: frame time, `VG` MV pass cost, image difference over a TAA sequence;
1 000 / 10 000 moving instances: CPU main thread (tracker) and GPU; destruction: fracture/import
time, break → pieces latency, frame time while 64 / 256 pieces fall, triangles and memory vs
MeshRenderer pieces; RT (quality level "Ray Tracing"): ray-traced shadows / reflections of VG rocks
with proxies vs the MeshRenderer originals, proxy triangle budgets.
Media: side-by-side videos "MeshRenderer | VGeo" with stats (rock wall destruction; moving rocks
with TAA/motion blur), RT stills.

*Tests*: previous-transform bookkeeping (moved / stopped / removed); TAA sequence of a moving VG rock
matches the MeshRenderer reference (no ghost trail) — MV pass correctness; fracture: every piece
closed (even edge multiplicity), pieces' volume = source volume, union renders like the intact mesh;
proxy: triangle budget respected, cut error monotonic with the budget; RT proxy is in the RTAS
(ray-traced shadow of a VG rock matches the MeshRenderer's).

**Risks**

* Motion vector pass through BRG: whether HDRP's MV renderer list picks up procedural BRG draws with
  `HasMotion`, the pass's MRT layout (MV, optional decal buffer, normal buffer — the normal buffer
  must not be overwritten: `ColorMask 0` on it), and the MV pass position (after the GBuffer when the
  full depth prepass is off).
* Expansion-path motion vectors may be impossible without engine-side flags (then camera-only).
* Voronoi fracture robustness: near-degenerate cuts, cap loops with holes (tunnels through the mesh),
  T-junctions between caps and clipped triangles; the builder needs welded, manifold pieces.
* `forceRenderingOff` renderers may be skipped by `CullInstances` (then Manual RTAS or a layer).
* Many small dynamic instances: per-instance CPU work (hasChanged polling, dirty ranges scattered
  over the instance buffer), and instance culling of hundreds of moving pieces with HLOD-less meshes.

**Results**

*Motion vectors.* HDRP's full-screen debug "motion vector intensity" of one step of a moving rock,
VG vs the same rock as a MeshRenderer at the same pose (`MotionTests`): translation 34 of 31 391
moving pixels differ by > 24/255, rotation 61 of 30 404; the frame after the rock stops and a static
rock under a static camera: 0 pixels. Two bugs found on the way: HDRP/Lit disables its own
MotionVectors pass and `CopyPropertiesFromMaterial` carried that into the resolve twins
(`SetShaderPassEnabled("MotionVectors", true)`); the transform trackers ran after the world's frame
start, so moved objects were drawn one frame late (now `VgWorld.BeforeFrame`).

*Many moving instances* (Edit Mode render requests, `AgentScripts/M9Perf.cs`, 327K-triangle rock):

| Instances | VG frame start, still | all moving (before → Burst tracker) |
|---|---|---|
| 1 000 | 0.19 → 0.08 ms | 0.68 → **0.32 ms** |
| 10 000 | 1.34 → 0.30 ms | 5.47 → **2.08 ms** |

The remaining cost of 10K moving instances is the motion bookkeeping (hash sets) and the scattered
dirty uploads.

*Ray tracing proxy* (quality level "Ray Tracing", ray-traced directional shadow, `RayTracingTests`):
without a proxy the VG rock casts no ray-traced shadow (3 788 pixels differ from the MeshRenderer
reference); with a 20K-triangle proxy 119 pixels. `forceRenderingOff` renderers are in HDRP's RTAS,
no manual build mode needed. Found: switching the quality level recreates the pipeline and the VG
visibility-buffer RTHandle leaked into the new RTHandle system (errors, then wrong buffer sizes in
later frames) — now released on `RenderPipelineManager.activeRenderPipelineDisposed`.

*Destruction.*
* Fracture of the 82K-triangle test rock into 16 cells: 14 pieces, every piece closed (0 odd edges),
  total volume = source volume (3.64648 both), 4.2 s. The M9 demo boulder (327K triangles, 24 cells):
  22 pieces, 19.6 s fracture + 0.6 s VG build (import time, once).
* Sections with holes (a plane below the rim of a dent) happen on ordinary rocks: bridged into the
  outer loop (Eberly) before ear clipping.
* A broken rock at rest renders like the intact one: 22 / 5 / 0 pixels > 48/255 at 1× / 4× / 12×
  distance, no interior (magenta in the test) visible — the pieces' DAGs keep their shared border
  closely enough at 1 px.
* Break: 6–49 ms main thread for 12 pieces (instance registration, convex cooking of tiny pieces).
  Tiny pieces whose coarse cut has < 4 distinct points use their own triangles as collider source
  (PhysX rejected them and they fell through the floor). Pieces use `ContinuousSpeculative`
  collision (a 0.1 m floor was tunnelled at 6 m/s).
* Physics (`Physics.Simulate`): 9 pieces fall 1.25 m on average and rest on the ground (lowest
  collider 1 mm into it = contact offset); up to 9 moving instances, 0 after settling.

*Demo scene `M9_Sample`* (HDRP sample scene + 100 VG rocks of M2_Rocks; 370 renderers converted,
54 transparent ones kept; Starter Assets third-person character walking by scripted input to the
golden ball; five boulders dropped from the sky beside the path and broken on landing, a rain of
rocks on both sides; debris on a layer that ignores the character, so every run is the same walk;
`AgentScripts/M9Scene.cs`, `tools/m9_video.py`): 600 frames, 2×2 video
`01_walk_destruction_2x2.mp4` (MeshRenderers | VGeo / VGeo triangles | VGeo cycling debug
views), every panel played at its measured frame rate (the game clock runs with the wall clock, each
frame takes the frame time measured at its game time): MeshRenderers **45.8 ms** GPU median
(p95 80.1, CPU 52.9 ms, ~990 draw calls, 50–290 M triangles over all passes) vs VGeo **7.05 ms**
(p95 8.1, CPU 7.2 ms, ~366 draw calls, 0.14–0.86 M camera triangles, up to 28 MB of 40 MB pages
resident, up to 83 moving instances), with baked lightmaps (follow-up below). An earlier recording
(63.7 vs 6.98 ms) had the boulders on the path: the character was blocked and the runs diverged.

**Tests**: 28/28 EditMode tests pass. New: `MotionVectors_MovingInstance_MatchesMeshRenderer`,
`RayTracedShadow_OfProxy_MatchesMeshRenderer` (skipped without DXR / a ray tracing quality level),
`Fracture_PiecesAreClosed_AndPreserveVolume`, `Destructible_BrokenAtRest_RendersLikeIntact`,
`Destructible_PiecesFallOnTheGround_AsMovingInstances`.

**Open items**

* Expansion-path materials (alpha test, custom shaders) get camera motion only: moving VG objects
  with such materials ghost under TAA.
* ~~Lightmaps~~: done in the M9 follow-up below (baked lightmaps; realtime/Enlighten lightmaps
  and terrain lightmaps are not supported).
* GI bake proxy (proxy mesh contributing to baked GI) not done.
* Fracture: closed sources only; import time grows with the triangle count (ear clipping of long
  cap loops); no runtime fracture.
* 10K moving instances still cost 2 ms of main thread.
* ~~TODO (after M9): multi-view shadow culling~~: done (`batchShadowCulling`, follow-up below).

### M9 follow-up — baked lightmaps

**Why**: the sample scene is lit by baked lightmaps (2 × 2048² RGBAHalf + directional, APV for
dynamic objects). Converted objects were lit by probes only, so interiors (the dome with the golden
ball) looked flat and bright next to the baked MeshRenderers.

**Plan / risks**: HDRP samples lightmaps per draw (`unity_LightmapST`, `unity_LightmapIndex`), but a
resolve draw covers every instance of a material bin → per-pixel values. Risks: HDRP's lightmap
path is compile-time (`LIGHTMAP_ON`), a bin mixes lightmapped and probe-lit instances; the
lightmaps are separate textures.

**Implementation**
* Bins are keyed by (material, lightmapped): lightmapped instances get bins of their own whose
  resolve twins enable `VG_LIGHTMAP` / `VG_LIGHTMAP_DIR` (`multi_compile_local_fragment`, GBuffer pass).
* `VgResolveLightmap.hlsl` (included before the material code) defines `LIGHTMAP_ON`
  (+ `DIRLIGHTMAP_COMBINED`) and redirects `unity_LightmapST` / `unity_LightmapIndex` to static values
  that `VgBuildFragInputs` sets from the resolved instance: HDRP's own `SampleBakedGI` /
  `SampleShadowMask` run unchanged.
* Per instance: `VgInstanceGpu.lightmapIndex` (former padding, still 192 B) and the scale/offset in
  `VG_InstanceLightmaps` (float4 per instance). Meshes without lightmap UVs use uv0 (like Unity).
* `VgWorld.Lightmaps.cs` copies `LightmapSettings.lightmaps` (colour, directionality, shadow mask)
  into texture arrays (`Graphics.CopyTexture`, GPU only) — the layout HDRP samples under DOTS
  instancing — and sets them on the lightmapped twins; checked every 60 frames (scene loads, bakes).
* `VirtualGeometryRenderer` takes `lightmapIndex` / `lightmapScaleOffset` from the converted
  (disabled) MeshRenderer on its GameObject; `VgWorld.AddInstance(..., lightmapIndex, scaleOffset)`
  for custom use.

**Results**: `M9_Sample`, 266 of 469 VG renderers lightmapped → 12 lightmapped bins of 27 resolve
twins. The dome interior matches the MeshRenderers (mean difference 2.1 / 2.0 of 255 in two
views, before: probe-lit walls clearly brighter; `M9_Dynamic_Destruction/06_lightmaps_before_after.jpg`).
`Lightmap_OfConvertedRenderer_MatchesMeshRenderer`: synthetic red→blue lightmap on the test rock,
VG vs MeshRenderer 62 pixels > 24/255 (mean 0.96), the same VG instance without its lightmap
18 418 pixels (mean 5.63). 29/29 EditMode tests pass.

**Open items**: all lightmaps must share size and format (texture array; others are skipped with a
warning); lightmaps are baked from MeshRenderers, so bake before converting (or revert, bake,
convert again); realtime (Enlighten) lightmaps, terrain lightmaps and expansion-path materials are
not lightmapped.

### M9 follow-up — Terrain Sample demo: shadow LOD, occluders, batched cascade culling

**Why**: `M9_TerrainDemo` (converted copy of the Terrain Sample Asset Pack's `TerrainDemoScene`:
16 terrains of 1 km, 2049² heightmaps, 9237 SpeedTree trees, details, 60 rock meshes; quality
"Ray Tracing (Realtime GI)") ran VGeo at 37 ms GPU vs 28.9 ms for Unity Terrain in the first
frames of the camera timeline.

Found (per-pass GPU profile, `GpuPassProfile`):
1. *Shadow LOD.* Low sun: the caster volumes of the near cascades reach kilometres of terrain,
   selected at the near cascade's texel LOD — 31 M triangles per cascade (1072 terrain tiles),
   visible-record overflow. Fix: `shadowCameraLod` (default on) — a shadow cluster is never finer
   than the owner camera needs it (the coarser of the shadow-texel and camera-pixel LOD; Unity
   Terrain's shadows use camera LOD too): 62 M → 6.5 M shadow triangles, no visual change.
2. *Occluder depth* drew every opaque renderer again, including alpha-tested foliage and grass
   (3.36 ms). Fix: `occluderAlphaTested` (default off): only renderers without alpha test occlude
   (0.12 ms).
3. *Cascade culling*: 4 cascades cost 1.23 ms of `VG.CullView` (camera 0.13 ms): ~17 dependent
   dispatches per split, mostly idle (the deferred M8 TODO).

**Plan (3)**: cull the splits of a receiver batch in one set of dispatches. Work items carry the
split in bits 28–30 of the instance index; per-split view data (planes, LOD terms, camera LOD,
receiver matrix and pyramid base, stats / args / raster slots) in a structured buffer; per-split
counters (40 uints each), bin triangle counts and cursors, visible-record and raster-list
sub-regions (region 0 split evenly); CullInstances runs one thread row per split, the traversal and
cluster culling share one queue; AllocateBins / PrepareShadowRaster run one group per split,
Expand / CompactShadow one dispatch with the split in the group z. Single-view kernels (cameras,
phase 2, shadows without receiver culling) keep their constants.

**Risks**: region 0 capacity per split drops to 1/N (overflow flags per split); FXC and the 8-UAV
limit of CullClusters (no new UAVs there); determinism of per-split record order (images must stay
identical to sequential culling: test `BatchedShadowCulling_MatchesSequential`).

**Results** (frames 30–90 of the camera timeline, GPU ms per pass, `GpuPassProfile`, 1080p,
RTX 3060, quality "Ray Tracing (Realtime GI)"):

| | frame GPU | `VG.CullView` | occluder depth | shadow triangles |
|---|---|---|---|---|
| Unity Terrain (scene: heightmap pixel error 20) | 28.6–28.9 | – | – | – |
| Unity Terrain at pixel error 1 (VGeo's detail) | 29.8 | – | – | – |
| VGeo before (stats run) | ~37 | – | ~3.4 | 62 M (overflow) |
| + camera-bounded shadow LOD | 33.9 | 1.21 | 3.36 | 6.5 M |
| + opaque-only occluders | 31.1 | 1.36 | 0.12 | 6.5 M |
| + batched cascades | 30.9 | 1.23 | 0.12 | 6.5 M |
| + rock Shader Graph on the shadow raster, idle expansion skipped | **30.5** | **0.80** | 0.12 | 6.5 M |

Batched cascade culling produces the same per-split triangles
(`BatchedShadowCulling_MatchesSequential`: 124388 / 37990 / 20106 / 3834 both ways) but saved
only 0.06 ms here: the cost was not the dispatch bubbles but work that scales with the scene —
the expansion of the rocks' Shader Graph clusters in every cascade (0.43 ms; the shadow raster
only takes HDRP/Lit, opt-in `shadowRasterShaders` for opaque shaders without vertex displacement)
and the index compaction of 6.5 M shadow triangles (0.47 ms). Stage samplers:
`VG.ShadowBatch.Cull` 0.13, `.Expand`, `.Compact`.

What stays: VGeo is ~1.9 ms slower than the scene's Unity Terrain, which draws with a 20 px
pixel error; at equal detail (1 px) the gap is ~0.7 ms. Trees, details, clouds and ray tracing are
~80 % of the frame and are not virtual geometry: the rocks use a Shader Graph (expansion path in
the camera too, no visibility-buffer resolve for Shader Graphs yet), foliage needs M11. 30/30 tests.

*Video* `07_terrain_demo_2x2.mp4`: the whole Cinemachine timeline once (113.8 s, 3415 frames,
evaluated manually at 1/30 s, `TerrainDemoDirector`; the scene loops it), 2×2 (Unity Terrain +
MeshRenderers | VGeo / triangles | cycling debug views), each panel at its measured frame rate.
Over the flight: Unity Terrain (pixel error 20) **22.6 ms** GPU median (p95 30.2, ~1360 draw
calls) vs VGeo **24.6 ms** (p95 32.2, ~1050 draw calls, 0.6–0.96 M camera triangles, ~6 M in the
cascades, 58–140 MB of 2126 MB terrain + rock pages resident). VGeo is ~2 ms slower over the
whole flight, consistently, with a terrain ~20× finer (1 px vs 20 px error).


---

## Roadmap after M9 (re-planned 2026-09-25)

Order requested after the Terrain Sample demo: close the rendering roadmap first (Shader Graph and
transparent materials, foliage), re-measure the demo at quality "High" with and without ray
tracing, and leave tooling, samples, tests and URP for the end (M12; M14 since RVT and VSM were added).

**Where the demo's frame goes** (Unity baseline, quality "High", frames 30–1230 of the flight,
`GpuPassProfile`, GPU ms; the same scene with the terrain's trees or details switched off):

| | frame | GBuffer | depth prepass | shadow maps |
|---|---|---|---|---|
| Unity (terrain 20 px, trees, details, 60 rock MeshRenderers) | 22.8 | 5.97 | 3.47 | 1.65 |
| without terrain trees (7 744 rock + 1 477 SpeedTree + 16 bush instances) | 21.3 | 5.94 | 3.31 | 0.84 |
| without terrain details (3.04 M grass / bush instances, 80 m draw distance) | 14.6 | 1.34 | 0.39 | 1.25 |
| VGeo today (terrain + 60 rocks as VG) | 24.3 | 6.57 | 3.32 | 1.51 |

Unity draws ~30 M triangles per frame (median of the flight, all passes), almost all of them grass:
the detail system has no LOD, and alpha-tested cards go through the depth prepass, the GBuffer and
the shadow maps. Grass is 8.2 ms of 22.8, the trees 1.6 ms, terrain + rocks ~3 ms. ~10 ms (sky and
environment 3.8, volumetric clouds 3.0, volumetric lighting 1.8, deferred lighting 1.5, post 1.3,
SSR / AO / contact shadows) do not depend on geometry: even with free geometry the frame cannot get
2× faster; the realistic target is the ~13 ms of geometry passes (frame ≈ 15–16 ms, ~1.4×).

## M10 — Shader Graph and every HDRP material on the GPU path, transparency

**Plan**

*1. Generated VG variants of material shaders ("pulled" passes).* Today a material that is not
plain HDRP/Lit goes through the vertex expansion: `Expand` writes world-space vertices into a
per-frame arena and the material's own passes draw it with an identity object matrix (object-space
Shader Graph nodes, vertex animation and per-object motion vectors are wrong; 48 B per expanded
vertex). Instead, an editor step generates a *VG variant* of the shader: the Shader Graph's
generated code (`ShaderGraphImporter.GetShaderText`, internal, via reflection) or the source of a
hand-written HDRP shader, with every rasterisation pass kept (DepthOnly, GBuffer, Forward,
ShadowCaster, MotionVectors, transparent pre/post passes, picking) and only the vertex entry
replaced: `VgPulledVert` reads the pass's triangle from a per-bin list of packed visibility IDs
(record, triangle), decodes the corner from the page pool, builds the pass's `AttributesMesh` and
calls the pass's own `Vert`, so the material's vertex graph (wind, displacement, custom
interpolators) runs unchanged. Object matrices come from a second BRG batch whose
`unity_ObjectToWorld` / `unity_WorldToObject` / previous matrices are per-VG-instance arrays;
`UNITY_SETUP_INSTANCE_ID` is redirected so `unity_SampledDOTSInstanceIndex` is the VG instance in
both stages (object space, `GetOddNegativeScale`, object motion vectors through HDRP's own MV pass).
* `Expand` writes one packed ID per triangle for such bins (no vertices); the draw is a BRG
  procedural indirect draw (`3 × triangles` vertices). The expansion stays the fallback for shaders
  without a variant.
* Variants are shader assets in the project (`Assets/VGeo Generated/Shaders`, regenerated when
  the source graph / shader changes; a registry in Resources maps source → variant at runtime); a
  variant that fails to compile is not used (expansion).
* Tessellation passes are not supported (expansion).

*2. Shader Graphs in the visibility buffer.* The generated variant gets a resolve GBuffer pass
(keyword `VG_RESOLVE`): tiles as in `LitResolve`; per pixel the three corners go through the pass's
own `VertMesh` (vertex graph, custom interpolators), the packed varyings are interpolated with the
ray-intersection barycentrics (a generated per-graph lerp over the `PackedVaryingsMeshToPS` fields),
unpacked with the graph's own `UnpackVaryingsMeshToFragInputs` and shaded by its
`GetSurfaceAndBuiltinData`. Opaque graphs without vertex displacement or alpha clip use it; the rest
draw pulled (M11 adds a programmable raster for alpha-tested / displaced ones).

*3. Transparent materials.* Transparent bins are drawn pulled (HDRP's sorted transparent passes with
the material's own state); each instance of a transparent material gets its own bin (up to a cap)
with `sortingPosition` = the instance's centre, so HDRP sorts them back to front like MeshRenderers.
The converter stops skipping transparent renderers.

*Measure*: Terrain Sample demo (the rocks' Shader Graph: pulled camera + shadows vs expansion vs the
visibility-buffer resolve), `VG.CullView` and expansion arena memory before and after, a transparent
test scene (MeshRenderer vs VG).

*Tests*: Shader Graph rock through VG (resolve and pulled) vs the MeshRenderer image; an object-space
graph (object-space position → colour) on a rotated, scaled instance; alpha-clipped HDRP/Lit pulled
vs MeshRenderer; overlapping transparent instances sorted like MeshRenderers; a variant that fails to
compile falls back to expansion.

**Risks**

* Text patching of generated Shader Graph code is tied to the HDRP / Shader Graph version (pass
  layout, `Vert` signatures, `UNITY_SETUP_INSTANCE_ID`); guarded by compile checks and tests.
* Shader variants and compile time: each graph gets a second shader with all its passes.
* DOTS instancing internals (`unity_SampledDOTSInstanceIndex`, raw vs constant-buffer batches;
  constant-buffer platforms keep the expansion).
* Per-pixel vertex-graph evaluation in the resolve (3 corners) can cost more than the graph's pixel
  work for heavy vertex graphs.
* Picking / selection passes through BRG with pulled draws.

**Results**

* Generated variants (`VgShaderVariantGenerator`, `Assets/VGeo Generated/Shaders`, registry in
  Resources) for every Shader Graph in the test project and the Terrain Sample (SpeedTree 8 bark /
  branch, TerrainGrass, Rock): all passes pulled, `UNITY_SETUP_INSTANCE_ID` redirected to the VG
  instance (per-instance matrices batch), `VG_RESOLVE` GBuffer / MotionVectors passes for the
  visibility-buffer resolve. Variants regenerate when the graph or the generator version changes.
* Shader Graph resolve vs MeshRenderer: mean |diff| ~0.8/255 (noise floor); object-space graph on
  a rotated, scaled instance and the lit graph pulled match their MeshRenderers
  (`ShaderGraphTests`); transparent instances get their own sorted bins (`maxSortedTransparentInstances`).
* The Terrain Sample's rock graph moved from the expansion to the resolve: no arena vertices for it,
  frame time unchanged within noise at that point (the frame was dominated by trees / details, M11).

## M11 — foliage: trees, grass, alpha-tested and animated clusters

**Plan**

* *Vertex streams*: optional uv2 / uv3 (SpeedTree 8 wind and LOD data) in the page format (format
  version bump, native builder), decoded into `AttributesMesh`.
* *Programmable raster*: bins with alpha clip or vertex displacement rasterise into the visibility
  buffer with their variant's `VgVisBuffer` pass (pulled vertices through the material's vertex
  graph, surface alpha evaluated, clip, visibility ID + depth); the resolve evaluates the same
  displaced corners. Each foliage pixel is then shaded once instead of prepass + GBuffer passes over
  every card. Shadows use the variant's ShadowCaster pass (pulled).
* *SpeedTree wind*: the per-instance wind parameters (`DOTS_ST_WindParam0..15` and history) of the
  tree's source renderer, captured from Unity's SpeedTree wind update per prototype, written into the
  per-instance batch.
* *Terrain trees → VG*: `VirtualGeometryTerrain` adds the tree instances of prototypes with a VG mesh
  (LOD0 of the prefab) as VG instances and sets `Terrain.treeDistance = 0` while active.
* *Terrain details → VG*: detail instances (`TerrainData.ComputeDetailInstanceTransforms`, 3.04 M in
  the demo) as compact GPU instances (position, Y rotation, scale) per prototype, culled per view by
  patch then per instance, drawn to the detail distance like Unity (with LOD inside it);
  `Terrain.detailObjectDistance = 0` while active.
* *Foliage LOD*: simplification of alpha-tested cards thins canopies and grass; the builder gets an
  area-preserving mode for foliage meshes (cards that survive are scaled to keep the covered area).

*Measure*: the Terrain Sample demo at quality "High" and "Ray Tracing": per-pass GPU profile and the
2×2 flight videos (Unity | VGeo / triangles | debug views), each panel at its frame rate.

**Risks**: grass is millions of tiny alpha-tested triangles, so the visibility buffer wins on
shading and overdraw only if the programmable raster is cheaper than Unity's prepass; foliage LOD
changes the look (area preservation); SpeedTree wind parameters are computed by the engine
(reachable only through internal API); 3 M detail instances need a compact instance path, not
`VgInstanceGpu` (192 B).

**Results** (Terrain Sample flight, frames 30–1230 of the camera timeline, 1080p, RTX 3060,
`GpuPassProfile`; every comparison below is from one editor session, noise ±0.3 ms between runs)

*Trees* (`VirtualGeometryTerrainTrees`): every tree instance becomes VG instances of its
prototype's LOD renderers. Alpha-tested foliage is not simplified (cards thin out): the prefab's own
LODs become discrete levels of source clusters, switched by HLOD records exactly where Unity's
LODGroup switches (LOD size, `lodBias`, and — found in this milestone — the prefab root's scale,
which Unity's terrain applies: 1.5 for the sample's Cypress, 6 for a rock; they were drawn that much
smaller and switched LODs too early). SpeedTree's smooth LOD (`LODFadeMode.SpeedTree`: vertices
lerp to the next LOD's positions in uv2 by `unity_LODFade.x`) is reproduced per instance:
`VgLodSwitch.morphStart`, the crossfade byte computed in `VgSetupInstance` from the camera distance
(vertex stages and the resolve's corners), so LODs no longer pop.

*Details* (`VirtualGeometryTerrainDetails`): detail patches as instances of source-cluster meshes;
density LOD thins them with the distance (hash per instance, keep (start / d)^3 from 25 m, the
survivors grow up to 2x to keep the covered area, fade over the last quarter of their range):
Unity's grass 8.9 ms → ~2.25 ms. Terrain tiles got a per-terrain pixel error (`PixelError`, 4 px
in the demo, like Unity's heightmapPixelError; visually identical, half the triangles).

*Programmable raster*: bins with alpha clip or a vertex graph rasterise into the visibility buffer
with their variant's `VgVisBuffer` pass (custom-pass renderer list of BRG draws of the arena; indices
record << 7 | vertex so shared vertices hit the post-transform cache, visibility ID per arena
triangle via `SV_PrimitiveID`). Grass and foliage cover 44–72 % of the screen in the flight; the
resolve evaluated the graph's vertex stage (wind, displacement) at the three corners of every
pixel's triangle and intersected the view ray with them. Now the raster also writes the pixel's
hardware barycentrics (`SV_Barycentrics`, DXC; D3D12 / Vulkan / Metal) and front face
(`_VgBaryBuffer`, `VG_BIN_BARYCENTRICS`): the resolve interpolates the varyings with them and takes
the position from the raster depth, so the moved positions are dead code. GBuffer 2.97 → 2.15 ms,
raster +0.10 ms, frame 18.73 → 18.01 ms; images match the intersection path (mean |diff| 2/255).
Sharing corners inside 2×2 quads was measured first and rejected: only ~25 % of foliage pixels
(7–11 % of grass) lie in quads of one triangle.

*SpeedTree wind*: Unity's `SpeedTreeWindManager` (internal) only serves renderers registered with
the GPU Resident Drawer (a hidden source renderer lands in `invalidRendererGroupID`, parameters stay
zero), so the wind is re-implemented: `VgSpeedTreeWindParams` copies the tree's SpeedTree 8 wind
configuration from its `SpeedTreeWindAsset` in the editor (oscillator frequencies, strength curves,
gusts, branch / leaf / frond settings), `VgSpeedTreeWindSimulation` advances strength and direction
under the scene's directional WindZones (pulse, response, gusts) and accumulates the oscillator
phases; `VgWorld.Wind.cs` keeps one slot per distinct configuration at the end of the per-instance
batch buffer and one BRG batch per slot (`DOTS_ST_WindParam*` / `DOTS_ST_WindHistoryParam*` as
per-batch values); bins are keyed by slot. Motion (frame differences with the camera held) is
80–90 % of Unity's. Cost +0.52 ms with the intersection resolve; with barycentrics the resolve no
longer evaluates it.

*Measured and not done*: HZB occlusion for programmable bins (phase 2 for foliage) — an experiment
deferring them changed nothing (the flight is in open valleys, grass exists only near the camera);
ray tracing proxies for trees — at quality "Ray Tracing" the terrain keeps its trees in the ray
tracing acceleration structure even with `treeDistance` 0, so ray-traced shadows of VG trees match
Unity's.

| GPU ms | Unity | VGeo |
|---|---|---|
| "High": frame | 23.16 | **17.96** |
| GBuffer | 6.09 | 2.15 |
| depth prepass | 3.51 | – |
| shadow maps | 1.68 | 0.99 |
| visibility buffer (HW + SW + programmable raster, HZB, phase 2) | – | 1.69 |
| `VG.CullView` / after depth (HZB history, shadow culling) | – | 0.76 / 0.72 |
| "Ray Tracing (Realtime GI)": frame | 25.30 | **21.06** |

Progression at "High" (VGeo): 17.75 ms after density LOD and terrain pixel error → +0.52 wind →
+0.3 correct tree scale (bigger Cypress and rocks) → −0.72 barycentric raster → 17.96 ms.

**Open items** at that point: TAA ghosting of swaying leaves, the pop of the last LOD into the
billboard, twice the shadow culling cost at "Ray Tracing" quality — done in the follow-up below.

**Follow-up**

*Shadows at "Ray Tracing" quality*: not more cascades (both qualities have 4, at the same
distances). HDRP's ray tracing "Extend Shadow Culling" (on by default) replaces the camera's shadow
culling planes by a box of the far plane's size, so that off-screen casters reach ray-traced effects;
a split's planes then bound only the cascade's light-space box extended toward the light, and every
caster in it passed: 7.1 M instead of 1.6 M shadow triangles per frame (cascade 0: 8979 instances
instead of 392); the receiver culling (visible volume) did not recover it. Directional splits now
also bound their casters like Unity's shadow caster culling (`shadowCasterFrustum`): the owner
camera's frustum up to the far side of the split sphere, extruded toward the light (faces turned away
from the light + silhouette planes), widened by the receiver margins. VG casters only ever shadowed
what the camera sees (receiver culling), so no visible change; "High" keeps its numbers (HDRP's
planes did this already). "Ray Tracing" frame 21.06 → 19.49 ms: shadow maps 1.80 → 1.14,
`VG.CullView` 1.77 → 0.85, after depth 1.63 → 0.75.

*LOD crossfade*: the sample's SpeedTree prefabs use `LODGroup.animateCrossFading` (fade width 0,
`crossFadeAnimationDuration` 0.5 s): after the switch from the last mesh LOD to the billboard both
are drawn and dithered for half a second. `VgLodSwitch.fadeDuration` reproduces it: per camera (4
slots) and record, `UpdateLodFade` keeps the side the camera last switched to and when (a switch back
during a fade continues from the mirrored progress); camera views draw both sides of a fading
record, the programmable raster dithers them with complementary thresholds of one screen-space hash
(`VgLodDither`), shadow views switch at once. `fadeStart` is the non-animated band
(`LOD.fadeTransitionWidth`, like the GPU resident drawer). Checked with the fade stretched to 20 s and
the pixel error changed under a held camera: 766 of 1477 tracked records fading right after the
switch (`DebugReadLodFade`), dithered trees without TAA.

*Motion vectors of animated foliage* (`rasterMotionVectors`): the programmable raster of graphs
that move vertices also writes each pixel's motion (third target, RG16F): the vertex graph at
`_LastTimeParameters` and with the SpeedTree wind history (`g_VgWindHistory`: the generator wraps
`SpeedTreeWind_float`; the graph computes the history position but leaves it unused, so Unity's
SpeedTree 8 trees have no wind motion vectors) under the previous object matrix, per vertex and
interpolated (foliage triangles are small). Beyond `rasterMotionDistance` (60 m) the wind moves by
less than a pixel per frame and only camera / object motion is written (no second graph
evaluation). The LitResolve MotionVectors pass (`VG_MOTION_FROM_RASTER`) copies it into HDRP's
buffer over the bin's tiles, every frame (object motion range). With the camera held, HDRP's
motion-vector debug view shows the swaying leaves and grass (before: zero). Cost at "High" 0.33 ms:
raster +0.17 (interpolating both clip positions per pixel: +0.22), the copy 0.16.

*Grass distance* (seen on the benchmark video): the density LOD thinned every detail from 25 m,
while the Terrain Sample's detail graphs fade their instances out themselves over their own ranges
(`Distance_Fade_Start` .. `End`: grass 40–80 m, bushes 40–150, heather 75–200, Grass_C 100–200), so
far heather and bushes were much sparser than Unity's. An instance now carries its own thinning start
(`VgInstanceGpu.flags` bits 16–31, metres; the view's `densityLodStart` stays the minimum), placed in
that range by `VirtualGeometryTerrainDetails.densityLodFadePoint`: 1 (default) = where the shader has
faded it out, only instances already invisible are dropped: Unity's look; 0 = where the fade starts.
The Unity-equal grass is expensive for virtual geometry too (far grass: tiny, alpha-tested,
wind-animated triangles, with shadows): "High" frame 17.71 → 22.02 ms (programmable raster 1.19 →
3.72, `VG.CullView` 0.79 → 1.60, shadow maps 0.97 → 1.32); fade point 0: ~19.2 ms, 0.5: 21.25 ms.

*Debug views in heavy scenes*: they expand every visible triangle into the arena; with the
Unity-dense grass the triangles view has 7.7 M camera triangles and the 4 M-vertex arena overflowed,
dropping different clusters every frame (flicker). An arena overflow reported by the stats readback
now grows the overflowing buffer x2 on the next frame, up to 4x the setting (here 16 M vertices,
768 MB, only while a debug view needs it).

| GPU ms (same run each) | Unity | VGeo |
|---|---|---|
| "High": frame, details thinned from 25 m | 22.81 | **17.71** |
| GBuffer | 6.11 | 2.02 |
| depth prepass | 3.48 | – |
| shadow maps | 1.67 | 0.97 |
| visibility buffer (programmable raster with motion: 1.19) | – | 1.95 |
| `VG.CullView` / after depth / motion-vector copy | – | 0.79 / 0.74 / 0.16 |
| "High": frame, grass like Unity's (default) | 22.69 | **22.02** |
| "Ray Tracing (Realtime GI)": frame, details thinned from 25 m | 24.90 | **19.20** |
| shadow maps | 2.10 | 1.07 |
| `VG.CullView` / after depth | – | 0.85 / 0.73 |

Whole flight at "High" (3385 frames, median of the video's stats run), grass like Unity's: Unity
20.17 ms (p95 30.33), VGeo 18.94 ms (p95 26.96), draw calls 1173 vs 269.

**Open items**: VG LOD scales with the render height while Unity's LODGroup does not (identical at
1080p); the wind is a re-implementation (same configuration, not bit-exact motion); crossfade and
raster motion need the programmable raster (opaque graphs without vertex animation switch at once);
ray-traced reflections / GI see VG shadow casters only where the camera does (receiver culling, now
also the caster frustum); edit-mode probe cameras without a target texture take the Game view's
height for LOD.

## Enemies port and first public preview (0.11.2-preview, 2026-09-26)

**Enemies (Unity's cinematic demo) in UNaniteUnity** — environment, tunnel, props and the rigidly
skinned opening floor (split per bone) as virtual geometry, 1271 renderers, 13 M source triangles.
Result (RTX 3060, editor): frame time on par with Unity (28.6 vs 29.3 ms full scene, ±1 ms between
runs) with 3–4× fewer draw calls; ~60 % of that frame is ray tracing, lighting and hair. Engine fixes
found on the way: UVs with NaN/inf/FLT_MAX are sanitized at build (SpeedTree .st lightmap UVs);
submeshes beyond the material list are not drawn; Shader Graphs with a resolve pass use the shadow
raster; Expand runs over a list of the clusters that need it (shadow Expand 0.8 → 0.04 ms, 4th raster
list, VG_RasterListsIn SRV alias for the 8-UAV limit); the shadow raster is procedural (384 vertices per
record, no per-triangle index writes); the native-builder dependency is registered synchronously
(editor start: 20 min of .vgmesh reimport → 37 s).

**Player builds (first time outside the editor).** Runtime twins copy source keywords that a build
strips ("LitResolve variant not found", nothing drawn): `VgShaderVariantBuildStep` writes temporary
twin materials to a Resources folder during the build. Page files, the native builder and the compute
shaders already worked. Empty `Assets/StreamingAssets` left by the page step is removed.

**.unitypackage install (Assets/VGeo).** Shader includes are relative; `VgPackagePaths` finds the
root for the shader generator and the native DLL (`Plugins/win-x64` with every platform disabled, as
`~` folders cannot be in a .unitypackage). Welcome window (`VgWelcomeWindow`, startup checkbox).
Converter: renderers are skipped only when all their materials are transparent (mixed ones convert).

**Public preview:** github.com/anomal3/UNanite-Demo (demo project on the plugin in Assets/VGeo,
Windows build 12.9 ms VGeo vs 94 ms MeshRenderers, plugin .unitypackage, PDF manual). License
GPL-3.0-only with an attribution term (section 7(b)), see NOTICE.md. EditMode tests 31/34 at DX11_High
(the 2 failures + 1 skip also fail on the previous commit: project settings changed by the Enemies import).

## M12 — runtime virtual texturing of virtual geometry terrains (RVT)

Requested 2026-09-27 together with virtual shadow maps ("RVT and VSM", in that order).

**Plan**

The visibility-buffer resolve of a VG terrain runs HDRP TerrainLit's splat blend for every pixel of
every frame: two control maps, up to 8 layers × (albedo, normal, mask) with height blending, plus four
heightmap taps for the per-pixel normal. Most of that is the same from frame to frame. A runtime
virtual texture caches the *blended surface* (albedo, AO, normal, smoothness, metallic) in tiles and
the resolve samples the cache instead.

* *Virtual texture per terrain.* Virtual size `2^k` texels over the terrain (`rvtTexelsPerMeter`,
  default 64 = 1.6 cm; capped at 2^17), mips down to one tile, tiles of 128 × 128 texels plus a
  4-texel border (136 × 136 in the atlas).
* *Physical atlas* shared by all terrains: two textures of `rvtAtlasTiles` (default 24 × 24 = 576)
  tiles: RGBA8 sRGB (albedo, AO) and RGBA8 (world normal x / z, smoothness, metallic), 85 MB.
* *Page table*: one `StructuredBuffer<uint>` for all terrains (per terrain an offset, mip-major; entry
  = atlas tile + 1, 0 = not resident). The top two mips of every terrain stay resident, and the
  resolve walks up to the nearest resident ancestor, so a lookup always finds data (blurrier, never
  missing). Updates are scattered by a compute kernel from a small per-frame list.
* *Feedback (GPU → CPU)*: a compute pass after the visibility raster reads one pixel per 4 × 4 block
  (the pixel jittered over 16 frames), keeps pixels of terrain bins with an RVT, rebuilds the terrain
  UV from depth and the mip from the UV footprint (the same formula as the resolve), and marks the tile
  and its trilinear partner in a per-terrain bit set; first markers append the tile to a list that is
  read back asynchronously (like the page-streaming feedback of M7).
* *CPU residency* (pure C#, unit-testable): LRU over atlas tiles, requests coarse mips first, up to
  `rvtTilesPerFrame` (16) bakes per frame; tiles unused for a while are the eviction candidates.
* *Bake*: a new pass of `Hidden/VGeo/TerrainLitResolve` ("VgRvtBake") drawn into the tile's atlas
  viewport with the terrain's own resolve material (same layers, control maps, keywords): TerrainLit's
  splat blend at the tile's texel footprint (implicit derivatives pick the layer mips), the heightmap
  normal combined with the layers' surface gradient → final world normal.
* *Resolve*: keyword `VG_TERRAIN_RVT`: mip from the UV derivatives (minor axis, anisotropy clamped to
  4:1), trilinear between two page-table levels, anisotropic bilinear taps inside the tile (border 4).
  Pixels that need detail finer than mip 0 (close to the camera) keep the direct splat blend, blended
  with the cache over one mip, so close-up quality is unchanged.
* *Invalidation*: `RefreshMaterials` (layers, splats) and runtime height edits drop the tiles of the
  touched area.

**Measure**: `M8_Japan` / `M9_TerrainDemo` GBuffer (resolve) time and frame time with RVT off / on,
tiles baked per frame while flying, image difference cache vs direct (away from the near field),
memory.

**Risks**

| Risk | Mitigation |
|---|---|
| Blurrier than the direct blend (texel density, trilinear) | direct blend below mip 0; anisotropic taps; density setting; image comparison in tests |
| Feedback latency (readback 2–3 frames) → blurry tiles after camera cuts | resident top mips as fallback; coarse-first requests; bake budget |
| 8-bit normals band on smooth slopes | compare lit images; a 16-bit normal format as fallback option |
| Tile seams (bilinear across tiles, mip transitions) | 4-texel borders baked with the same shader; trilinear between levels |
| Decals / debug views / motion vectors of the resolve | unchanged: the surface feeds the same `GetSurfaceAndBuiltinData` path |
| The resolve is already cheap in some scenes → small gain | measured honestly per scene |

**Implementation (2026-09-27)**

Written at night without the editor (C# built offline from Unity's project files, shaders compiled
offline with DXC / FXC against HDRP 17.4's includes), validated in the editor the next day. The
residency is unit-tested (6 tests, pure C#).

| Part | Where |
|---|---|
| page-table layout, LOD, sampling (trilinear, anisotropic, nearest resident ancestor) | `VgRvt.hlsl` |
| heightmap normal shared by resolve and bake | `VgTerrainNormal.hlsl` |
| resolve with the cache + direct blend below mip 0 | `VgTerrainLitData.hlsl` (`VG_TERRAIN_RVT`) |
| tile bake pass | `VgTerrainLitResolve.shader` (`VgRvtBake`) |
| feedback, bit reset, page-table scatter | `VgRvt.compute` |
| residency (LRU, pinned top mips, coarse first, budget, invalidation) | `VgRvtResidency.cs` |
| atlas, page table, per-frame flow, stats (`TerrainRvtStats`) | `VgWorld.Rvt.cs` |
| terrain registration, `InvalidateVirtualTexture`, height edits | `VirtualGeometryTerrain(.Edits).cs` |

**Results (2026-09-27, RTX 3060, 1920 × 1080, quality `DX11_High`)**

*It works:* `RvtTests.Render_VirtualTextureMatchesDirectBlend` (two textured layers, 128 m terrain):
119 tiles baked on demand, settled after 18 frames; the cached surface vs the direct blend mean
|diff| **0.59 / 255**, 77 of 230 400 pixels > 24; switched off again: 0.004 (noise). Tiles stream
in coarse-first from the resident top mips, so there is never a hole, only a short blur.

*It does not pay off in our scenes:*

| Scene | direct blend | RVT |
|---|---|---|
| `M9_TerrainDemo`, whole Cinemachine flight (3385 frames, GPU median) | 11.23 ms | 11.32 ms |
| `M8_Japan` panorama: GBuffer / frame | 0.72 / 4.64 ms | 0.60 / 4.62 ms |
| `M8_Japan` volcano: GBuffer / frame | 0.65 / 4.35 ms | 0.66 / 4.45 ms |
| `M8_Japan` valley (close to the ground): GBuffer / frame | 0.99 / 5.53 ms | 1.16 / 5.75 ms |

* The direct splat blend in the visibility-buffer resolve is already cheap (0.6–1.0 ms for the whole
  GBuffer at 1080p): it runs once per pixel, after the visibility buffer, never for hidden surfaces.
* A cache lookup is not free either: page-table walk to the nearest resident mip, two textures × two
  mips with explicit gradients; in the crossfade band (mip 0–1, the ground close to the camera) both
  paths run.
* Multi-kilometre terrains overflow the default atlas (576 tiles, 85 MB): the terrain-demo flight
  baked 7953 tiles (2.3 per frame) with the atlas full.

`terrainVirtualTexture` stays **off by default** (documented as experimental). It is the right
tool where a terrain shader is much heavier than HDRP TerrainLit (triplanar, many height-blended
layers, procedural detail) or at 4K on weaker GPUs; next steps there would be a hard switch at mip 0
instead of the crossfade, one packed array texture (one fetch), and a larger atlas / density per
terrain size.

Issues found in the editor: the render test compared two images without the terrain (Unity drew its
own terrain before the VG registration, shader variants still compiling) and measured its noise
floor with the cache on - now the view must be covered, the cache must differ measurably from the
direct blend (0.59 vs noise 0.005) and stay within 3 / 255.

## M13 — virtual shadow maps for virtual geometry (cached shadow pages)

**Plan**

HDRP renders every shadow split from scratch every frame; VG does per-frame culling + raster of every
split (Enemies: 2–8 M shadow triangles in 7 area-light views per frame although the hall is static).
Nanite's answer are virtual shadow maps: page-granular shadow depth that is cached until something in
the page changes. Constraint: stock HDRP samples its own shadow atlas, so the cache must be delivered
*into* that atlas.

* *Cache entries*: one per receiver-culled shadow split (light, split, owner camera) drawn with the
  shadow raster; pages of 128 × 128 texels of the split's own atlas grid (exact matrices, resolution,
  slope bias and z-clip of HDRP's shadow request, read from HDRP's request storage).
* *Physical page pool*: one `R32_UInt` texture (default 8192 × 4096 = 2048 pages, 128 MB) storing
  light-space linear depth (atomic min of the float bits); a free list on the GPU; pages not needed for
  a while go back to it.
* *Needed pages*: from the receiver pyramid VG already builds per split (receivers of the current
  camera depth), dilated by one page for filter kernels.
* *Dirty pages* = needed ∧ (new ∨ invalidated). Invalidation: world spheres (previous and current) of
  VG instances that moved, appeared or disappeared this frame, projected into every cached split;
  whole entries reset when the split's matrix / resolution changes (perspective) or its light rotates;
  streaming commits reset all entries.
* *Directional cascades* move with the camera in texel steps: pages are addressed in global
  light-space texel coordinates (toroidal page table), depth relative to an anchor plane → scrolling
  reuses every page still inside the cascade.
* *Render dirty pages*: the existing batched culling with a *dirty pyramid* in place of the receiver
  pyramid (a caster survives only over dirty pages), texel LOD only (no camera LOD / caster frustum:
  cached pages must hold every caster); raster by our own draw in the AfterOpaqueDepthAndNormal pass:
  the shadow raster's vertex pulling, a pixel shader that writes `InterlockedMin` into the page of its
  texel when the page is dirty (slope bias like HDRP's `SetGlobalDepthBias`).
* *Composite*: in HDRP's shadow pass, one BRG procedural draw per cached split: a quad per needed page,
  the pixel shader converts the cached light depth to the split's device depth (`SV_Depth`, pancaking
  by clamping). Non-VG casters and the expansion bins (alpha-tested, displaced) keep rendering every
  frame on top of it (a second, per-frame culling of those bins only).
* Views without the custom pass, cached HDRP shadows and ray-traced lights keep the current path.

**Measure**: `M9_Sample`, `M9_TerrainDemo` and Enemies: shadow-map pass + `VG.*` shadow samplers with
VSM off / on, static camera, flight, moving objects; pages rendered per frame; image comparison of
the lit frame VSM on vs off (identical up to the noise floor is the target).

**Risks**

| Risk | Mitigation |
|---|---|
| Depth or bias mismatch with HDRP's own raster (acne, peter-panning) | same device matrices and slope-bias formula; image test on vs off |
| Reading HDRP's internal shadow requests (resolution, bias, viewport) | reflection once per frame with field offsets; the path turns itself off if the layout is not found |
| Pool overflow (many lights, camera cuts) | overflow flag → entries reset + warning; pool size setting |
| Invalidation misses (streaming, LOD switches, wind) | texel-only LOD; streaming commits reset; animated (wind) bins stay per-frame |
| No gain where the camera moves fast / lights move | measured; entries that reset every frame fall back to the per-frame path |
| EVSM (area lights) blurs the composited depth like HDRP's own | composite writes the depth atlas that HDRP blurs afterwards |

**Implementation (2026-09-27)**

Written at night (offline, see M12), validated in the editor the next day with
`VsmTests.CachedPages_MatchPerFrameShadows_StaticMovedAndScrolled` (static / moved caster / camera
moved, each compared with the per-frame shadow raster; a static frame must render 0 pages). Details
that differ from the plan:

* HDRP's shadow requests are matched to BRG splits by split index and matrices (the request's
  camera-relative view times `T(−camera)` against the split's culling matrix, GL or device
  projection); the render matrix is `deviceProjectionYFlip · view` of the request, so the cached
  raster and HDRP's atlas share texel rows exactly.
* The composite quad has a constant clip depth and writes `SV_Depth`, so HDRP's slope-scaled bias
  (zero slope) does not apply twice; the cached raster applies it itself (`ddx_fine` / `ddy_fine` of
  its depth, like `SetGlobalDepthBias(1, slopeBias)`).
* Cascades store the anchor frame's device depth (unclamped, from a varying) and the composite maps
  it to the frame's depth (`a · d + b`) and clamps (pancaking); a change of rotation or texel size
  resets the entry.
* Perspective entries reset when the split's culling matrix changes (the light or its cone moved).
* Invalidations run at the frame start for every entry with a table, with the matrices each entry was
  last rendered with; more than 65 536 changed casters in a frame reset everything.
* The per-frame culling of a cached split skips the shadow-raster bins (`VIEW_FLAG_SKIP_RASTER`), the
  cached culling keeps only them (`VIEW_FLAG_ONLY_RASTER`), in a view slot of its own.
* HDRP does not snap its cascades to texels (the offset between two frames is fractional, up to
  0.65 texel measured) and its matrices carry float noise of camera-relative math far from the
  origin (row changes of 1e-5–1.6e-4): pages are rendered on the anchor's texel grid (render matrix
  moved by the sub-texel offset), the composite reads `floor(atlas texel + offset)`, and every
  "same matrix" test has a tolerance of 0.1 texel at the map's edge.
* Streaming commits invalidate only the pages of the instances whose mesh got a page (their bounds),
  not the whole cache.
* One dispatch per kernel for all entries of a batch (`VG_VsmBatch`), one render target / UAV binding
  for the page raster of the batch.

| Part | Where |
|---|---|
| layouts, keys, ordered depth | `VgVsm.hlsl` |
| Begin / Release / Invalidate / Mark / Finalize / ClearPages / DirtyPyramid | `VgVsm.compute` |
| dirty-page raster (UAV-only, `InterlockedMax`) | `VgVsmRaster.shader` |
| composite into HDRP's atlas (BRG ShadowCaster) | `VgVsmComposite.shader` |
| HDRP request reader | `VgHdrpShadowRequests.cs` |
| entries, windows, tables, per-frame flow, stats (`VirtualShadowMapStats`, `LastVsmDecision`) | `VgWorld.Vsm.cs` |
| view flags | `VgCull.compute` (`AppendVisible`) |

**Results (2026-09-27, RTX 3060, 1920 × 1080)**

*It works:* `VsmTests` - static frame vs the per-frame shadow raster mean |diff| 0.03–0.06 / 255
(noise 0.02), a moved caster 0.02–0.03, the camera moved (cascades scrolled by (2, −14) texels)
0.02–0.04; a static frame renders **0 pages**. On the terrain-demo flight the cascades re-render
7.8 pages per frame on average (of 64–85 needed) instead of the whole maps.

*It does not pay off in our scenes* (GPU median, same session, VSM off / on):

| Scene | off | on | HDRP shadow pass off / on | VSM work (`VG.Vsm` + `VG.VsmRaster`) | extra culling |
|---|---|---|---|---|---|
| `M9_TerrainDemo` flight, `DX11_High` (3385 frames) | 11.23 ms | 11.36 ms | 0.86 / 0.57 ms | 0.34 ms | 0.47 ms |
| `M9_Sample` walk, `DX11_High` (570 frames) | 6.55 ms | 7.14 ms | 0.38 / 0.22 ms | 0.19 ms | 0.10 ms |
| Enemies, demo camera, `DX12_High` (450 frames) | 26.94 ms | 27.31 ms | 2.78 / 2.31 ms | 1.00 ms | 0.12 ms |

Frame times: GPU medians of whole runs; pass times: `GpuPassProfile` over frames 150–570 of a run
(`M9_TerrainDemo`, `M9_Sample`: default settings; Enemies: the video settings of `en_video2.py`).

* VGeo's per-frame shadows are already cheap: receiver culling (M6), the shadow raster and the
  fix below leave HDRP's shadow pass at 0.4–0.9 ms in the VG scenes; the cache saves 0.15–0.5 ms of
  it, while its bookkeeping (page marking over the receiver pyramids, dirty pyramids, the page
  raster) costs 0.2–1 ms plus a second culling pass per split (0.1–0.5 ms).
* HDRP's own behaviour defeats caching in cinematic content: cascades are refitted every frame when
  the camera's FOV animates (size changes of up to 1.5 %: the entry resets), Enemies' area lights
  move (perspective entries reset, "light moved" 155 times in 450 frames), and HDRP's dynamic shadow
  resolution gives splits like 409.75 texels that cannot be paged.

`virtualShadowMaps` stays **off by default** (experimental). What would make it pay: an early-out of
the cached culling and raster on the GPU when an entry has no dirty page (they run every frame now),
and - the real Nanite design - own clipmaps sampled by a screen-space shadow pass instead of feeding
HDRP's per-frame fitted atlas.

*A fix that came out of it and is on by default:* receiver culling kept every caster whose bounds
project entirely **outside** the shadow map ("the frustum test owns it") - but HDRP's split planes
can be much wider than the map (e.g. "Extend Shadow Culling" of ray-traced shadows), so all of them
reached the shadow raster (155 000 cluster records per frame in `M9_Sample`). Such casters cannot
write into the map; they are culled now (A/B with default settings): `M9_Sample` HDRP shadow pass
0.52 → 0.38 ms (frame 6.42 → 6.01 ms), `M9_TerrainDemo` 1.03 → 0.86 ms (frame 12.57 → 12.34 ms),
images unchanged (`ReceiverCulling_IsConservative`, `ShadowRaster_MatchesExpansion`).

Issues found in the editor (fixed): the VSM buffers were bound only at the frame start, so the first
frame's page raster (resources are created during culling) read nothing and its empty pages were
marked valid; every streaming commit invalidated the whole cache; see also the snapping / noise and
dispatch items above.

Tests (`DX11_High`, empty scene): 39 of 42 pass; `TransparentInstances_SortLikeMeshRenderers` and
`Streaming_ConvergesToAllResident_RootsHaveNoHoles_SmallPoolSettles` fail identically on the commit
before this work (project settings changed by the Enemies import), the ray-tracing test is skipped
at a non-RT quality. The first render test after a shader change can fail once (a variant still
compiling), a rerun passes.

Media: `Downloads/UNanite/M12_M13_RVT_VSM` - 2 × 2 videos (Unity | VGeo / triangles / debug views,
each at its measured frame rate) of the terrain-demo flight with trees and grass (Unity 12.53 ms vs
VGeo 10.93 ms GPU median, 1334 vs 239 draw calls, `DX11_High`) and of the `M9_Sample` character
walk with falling rocks (MeshRenderers 50.0 ms vs VGeo 6.27 ms).

*Correction (2026-09-27):* Play Mode in UNaniteUnity always runs at `DX12_High` since the Enemies
import (the editor's quality level is replaced when Play Mode starts; `SetQualityLevel` inside Play
Mode is ignored). The Play Mode numbers above labelled `DX11_High` were therefore most likely measured
at `DX12_High` (ray tracing enabled in the frame settings, no ray-traced effect active in these
scenes). Both sides of every comparison ran at the same level, so the comparisons hold; the label
does not. From now on the video tools switch ray tracing off per camera (frame settings) when asked
and print the level Play Mode actually used.

## M13b — sun shadow clipmaps (prototype, optional HDRP patch)

Decided 2026-09-27 after M13: feeding HDRP's per-frame fitted cascades cannot pay. The prototype
owns the sun's shadow completely: its own clipmap projection, cached pages, and a small optional
patch of HDRP so its lighting samples the clipmap directly. Main goal: **shadow quality** (sharp near
the camera, stable while the camera moves, no cascade seams); speed is measured too. Gate: only if it
clearly pays, it becomes a published option; otherwise the patch is reverted.

**Plan**

* *Clipmap*: N levels (default 10–12) around the camera, level *k* covers `extent0 · 2^k` metres with
  16384 × 16384 virtual texels (the D3D viewport maximum) = 128 × 128 pages of 128 × 128 texels.
  Orthographic along the sun, fixed rotation; pages addressed in global light-space page coordinates
  with a toroidal page table per level, so camera motion scrolls the clipmap and keeps every page
  that stays inside. Depth: linear light-space depth (no per-frame projection to match).
* *Needed pages*: one pass over the camera depth buffer (full resolution, 8 × 8 groups): world
  position → level by the pixel's world footprint (texel ≈ pixel, level bias setting) → page, plus
  neighbours within the filter radius. Coarser levels stay as a fallback for unmapped pages.
* *Physical pool, allocation, caching*: M13's pool (`R32_UInt`, free list, LRU), invalidation spheres
  of moved / added / removed VG instances projected into the light space; a page budget per frame
  (the rest falls back to a coarser level for a frame or two) against camera cuts.
* *Raster of dirty pages*: tiles of the clipmap (a rectangle of dirty pages) become orthographic
  shadow views that VG already knows how to cull and draw (receiver = dirty-page pyramid, texel LOD);
  first VG's shadow-raster bins (vertex pulling, `InterlockedMin` into the page like M13). Animated
  (wind) and alpha-tested casters invalidate their pages every frame - measured; if too costly they
  get their own per-frame layer.
* *HDRP patch (optional)*: HDRP is embedded (`Packages/`, not committed: a script copies the package
  and applies the diff). `GetDirectionalShadowAttenuation` (HDShadow.hlsl: deferred, forward, water,
  volumetrics all go through it) gets a uniform branch: if VGeo's clipmap is bound for the sun,
  sample it (PCF in texel space, normal-offset bias by the level's texel size, blend band between
  levels), optionally `min()` with HDRP's own cascades for non-VG casters. Declarations in one
  self-contained include inside the patched HDRP (no dependency on the VGeo package). Without the
  patch, or with VGeo off, HDRP behaves as stock.
* *HDRP's own sun cascades*: VG casters stop drawing into them while the clipmap is active;
  non-VG casters stay in HDRP's cascades (combined by the `min()`) or, with "clipmap only", the sun's
  shadow update mode becomes on demand so HDRP stops re-rendering them.

**Measure**: `M9_TerrainDemo` (4K and 1080p): quality - side-by-side stills near / mid / far and a
flight (swimming, seams, acne, peter-panning), HDRP cascades vs clipmap; speed - GPU median of the
flight, `VG.*` clipmap passes vs HDRP's shadow pass, pages rendered per frame, pool use.

**Risks**

| Risk | Mitigation |
|---|---|
| Patched `HDShadow.hlsl` recompiles every HDRP shader (long, editor crash seen before on pipeline switches) | patch once, compile at a non-RT setting, keep the diff to a few lines |
| The include must compile in every HDRP context (pixel, compute, ray tracing libs) | plain globals (`Texture2D<uint>`, `StructuredBuffer`), no keywords; RT libs keep the stock path |
| Wind-animated trees and grass invalidate their pages every frame | measured first; per-frame layer for animated bins if needed |
| Alpha-tested casters need the material's alpha in the page raster | first pass: VG's shadow raster bins only; expansion bins through a scratch-depth tile + copy |
| Pool overflow / camera cuts | page budget per frame + coarser-level fallback, pool size setting, stats |
| Quality worse than HDRP's filtered cascades (PCF kernel, bias) | stills side by side before any speed work; filter and bias settings |
| Non-VG casters (MeshRenderers) | stay in HDRP's cascades (`min()`), documented |

**Prototype (2026-09-27)**

* Levels are M13 cache entries in fixed slots (112-127): orthographic along the sun with a fixed basis,
  texel `t0 · 2^k` (default 4 mm .. 8.2 m over 12 levels of 8192²), window = integer texel offset of
  the camera on a world-fixed grid, depth = `-dot(sun, p) / 4096 + 0.5` (the same for every level and
  frame, no z clip). M13's release / LRU / invalidation / dirty pyramid / page raster are reused.
* `ClipmapRequest` (VgVsm.compute): per camera pixel, level = first texel ≥ pixel footprint × LOD
  bias, the pages within the filter + normal-offset reach of its texel and the same of the next coarser
  level get `VSM_REQUEST`; `MarkRequested` per level, coarse to fine, allocates / dirties within a page
  budget per frame (512). Culling: one view per level (4 side planes, texel LOD, shadow-raster bins
  only), batched with the dirty pyramids; raster with M13's `VsmRaster` (z clip off).
* Lookup `VgSunShadow` (VgSunClipmap.hlsl, copied into HDRP as VGeoSunShadow.hlsl): same level
  choice, coarser levels while a page is missing, normal offset + constant bias in texels of the level,
  4 × 4 tent PCF; one tap where HDRP itself uses `DIRECTIONAL_SHADOW_ULTRA_LOW` (volumetric fog).
  Patch: 15 lines in `GetDirectionalShadowAttenuation` (`HdrpPatch~`, `hdrp_patch.py` of the test
  project); `Clipmap` returns the clipmap's value where it has a page, `MinWithHdrp` the minimum.
* Crashes on the way (both fixed): the page tables grew past M13's 16 K slots and `GrowVsmTables`
  used `CommandBuffer.CopyBuffer` (sizes must match) - an exception in the middle of every frame's
  recording removed the D3D12 device (now a copy kernel, 64 K slots, and the clipmap turns itself off on
  any exception); the patched HDRP binds the clipmap globals in every lighting draw and a released
  buffer left bound crashed D3D12 ("invalid CBV_SRV_UAV descriptor") - `VgSunGlobals` rebinds
  domain-lifetime dummies whenever VGeo's buffers are released or replaced.

**First results (RTX 3060)**

* Works: 380-700 pages needed per frame, **0 pages re-rendered** per frame on a held camera (pool
  400-1200 of 4096 pages), no errors over repeated Play Mode entries with the clipmap on / off.
* Quality (`Downloads/UNanite/M13b_SunClipmap`): contact shadows of VG casters are much crisper than
  HDRP's cascades (under the dome's rim, the slots of the walkway grate in `M9_Sample`).
* Coverage: only shadow-raster bins reach the pages (HDRP/Lit, listed shaders, here also
  `HDRP/TerrainLit`); alpha-tested / wind-animated foliage (the trees and grass of `M9_TerrainDemo`)
  and MeshRenderers are missing in `Clipmap` mode - `MinWithHdrp` takes them from HDRP's cascades.
* Cost, `M9_TerrainDemo` flight, 2496 × 1404 + FSR (frames 150-570): frame 22.05 ms, `Clipmap`
  23.35 ms (+1.30), `MinWithHdrp` 24.23 ms (+2.18); upkeep 0.43 + culling of 12 levels 0.30 + page
  raster 0.13 ms, volumetric fog +0.28 ms (one tap; +1.2 ms with the filtered lookup). HDRP's own
  shadow maps (0.9 ms) still render, so nothing is saved yet.
* Next if it continues: foliage in the pages (alpha masks per bin in a texture array for the page
  raster; wind: per-frame invalidation of animated instances or static shadow pages), GPU early-out of
  the culling of levels without dirty pages, motion / stability test, penumbra (sun size).

## M14 — tooling, samples, tests, URP

The former M10 (Architecture §13), moved to the end. Scope agreed 2026-09-27: **tools, samples,
tests**; URP afterwards, only if it is needed before VGeo's own render pipeline.

**Plan**

*Tools*

1. **Scene Setup window** (`Tools > VGeo > Scene Setup`): an audit of the open scenes - every
   MeshRenderer, LODGroup, Terrain (heightmap, trees, details) with its status (virtual geometry /
   convertible / skipped and why: transparent, skinned, too few triangles, mesh not a project asset,
   particles / VFX), triangles, materials and the path each material takes (HDRP/Lit resolve, Shader
   Graph variant, programmable raster for alpha clip / wind, expansion fallback, unsupported), shadow
   raster capability. Filter, sort, select in the hierarchy; batch convert / revert through the existing
   converters (undo), generate missing Shader Graph variants, minimum triangle count. Summary: triangles
   and renderers before / after, page memory of the converted meshes.
2. **Settings presets and checks** in the settings inspector: Quality / Balanced / Performance
   (pixel error, shadow texel error, streaming pool, occlusion, software raster), warnings for
   experimental options and for project conditions VGeo cannot use (no compute / SM 6.6 for the
   software raster, forced dynamic resolution, missing Shader Graph variants).
3. **Profiler window** (`Tools > VGeo > Profiler`): live GPU time of every `VG.*` sampler and the
   HDRP passes around them, per-view statistics (`LastFrameStats`), streaming residency and pool use;
   "copy as text" for bug reports.
4. **Build check**: a pre-build report on top of the existing build steps (page files, generated
   shader variants, settings asset in the build).

*Samples* (`Samples~`, the Package Manager's Samples tab; HDRP, no large assets)

1. **Rocks** - a procedurally generated rock field (`ProceduralRock`), a camera flight, a runtime
   toggle virtual geometry <-> MeshRenderers and an on-screen stats panel.
2. **Terrain** - a procedural terrain converted to a virtual geometry terrain, LOD debug view toggle.
3. **Destruction** - a fracture asset, click to break, falling pieces.

*Tests*

1. The two tests that fail since the Enemies import (`TransparentInstances_SortLikeMeshRenderers`,
   `Streaming_ConvergesToAllResident_RootsHaveNoHoles_SmallPoolSettles`): the render rig must not
   depend on the project's HDRP asset (forced dynamic resolution + FSR of the Enemies assets, quality
   level switches).
2. Scene Setup: classification of known test objects, convert -> revert round trip leaves the scene
   as it was, presets apply what they claim.
3. Samples: each sample scene opens and renders virtual geometry without errors or warnings.

**Risks**

| Risk | Mitigation |
|---|---|
| The audit is slow on big scenes (Enemies: thousands of renderers) | per-mesh cache, incremental refresh, a virtualised list view |
| Samples depend on the project's HDRP setup (volume profiles, pipeline asset) | a minimal volume profile in the sample; the active pipeline asset otherwise; documented |
| Sample asset size / licences | procedural geometry and VGeo's own materials only |
| The render rig picks up project settings (dynamic resolution, quality levels, ray tracing) | the rig sets its camera's frame settings itself (no DRS, no ray tracing) |
| The package claims Unity 6000.2 but is only compiled against 6000.4 here | avoid 6000.4-only editor APIs; note it in the results |

**Notes during the work**

* `TransparentInstances_SortLikeMeshRenderers` (2026-09-27): the VG image is empty (no transparent
  rock at all) - not the project's HDRP asset (a default HDRP asset gives the same) and not VG's
  transparent path in general: a diagnostic outside the test rig renders transparent VG rocks correctly
  with a regular camera and with render requests (2 frames), at the rig's height (5000 m), with
  streaming on / off, with a mesh built in memory, when the VG component is added to an object that
  was a MeshRenderer, and with two transparent rocks of different materials (sorted, blended). The draws
  exist (one indirect draw per transparent bin with its indices). Still open: what in the rig differs
  (its volume with fixed exposure, the ground, muted scene lights, synchronous shader compilation).
  Side observation: transparent HDRP/Lit bins get the shadow-raster flag (their shadow caster pass is
  plain depth, so that is consistent with HDRP casting shadows of transparent objects).

### M14 quarry scene (2026-09-27): a dense scanned environment as sample and benchmark

**What**: `Samples~/QuarryScene` (Package Manager > Samples, HDRP): *Tools > VGeo > Samples > Quarry Scene*
imports a folder of Megascans downloads (Fab zips, Quixel Bridge `_3d_ms` zips, collections with a folder per
asset) and builds a terraced quarry from them (or from procedural rocks without downloads), converted to virtual
geometry; in Play Mode V switches to Unity's renderers, P plays the flythrough, H hides the stats overlay.

* Importer: HDRP/Lit prefabs (all LODs of all variants), a mask map packed on the CPU from metalness / AO /
  roughness (gloss), plants with opacity in the colour alpha, terrain layers for surfaces. The texture settings
  are written into `.meta` files before the import, from a template texture Unity itself configured: nothing is
  imported twice. **No AssetPostprocessor**: adding one made Unity reimport every texture and model of the
  project (2600 textures, 200 models - postprocessors are import dependencies of their asset types).
  Meshes without LOD files get Unity's Mesh LOD (the baseline a Unity 6 project would use).
* Builder: placement rules from each scan's own geometry - the area-weighted mean normal gives its openness
  and the direction its scanned surface faces: open rock faces clad the walls (long axis horizontal, facing
  pushed in front of the terrain wall, which stays a backdrop: its stretched texture and the S-shaped profile
  otherwise poked through), thin scans lie as ground patches, closed rocks become boulders / stones / scree,
  props are recognised by name (ruin walls, tables, barrels, sandbags...). Terrain 2049² over 400 m with 8
  Megascans layers (the TerrainData must be an asset before `SetAlphamaps`, set before they were lost).

**Scene**: 9 246 objects, 249 M triangles at LOD0 (138 Megascans assets), VG terrain 8 M triangles; conversion
32 s (16 074 renderers: the 2 268 plants with all their LODs), the whole build 53 s.

**Results** (1920x1080, DX12, native resolution, no ray tracing, GPU median ms; VGeo and Unity + Mesh LOD
measured in the same session):

| View | VGeo | Unity + Mesh LOD | Unity, no LOD |
|---|---|---|---|
| Overview | **8.1** | 13.3 (25 478 draws, 41 M tris) | 49.5 (252 M tris) |
| Camp | **6.8** | 10.0 | 18.4 |
| Wall and scree | **6.4** | 10.3 | 17.6 |
| Ruin | **6.2** | 12.0 | 43.8 |
| Channel | **6.6** | 11.5 | 45.8 |

VGeo: 1.5-1.9x Unity with Mesh LOD at full detail (VG: 0.7-3 M camera + 1.6-3.0 M shadow triangles, 135 draws).

**Bugs the scene found (fixed)**

1. *Unity Mesh LOD* (`ModelImporter.generateMeshLods`, 6000.2+): a submesh then holds the indices of every LOD
   (ranges relative to the submesh start, LOD0 first); the builder read them all - every LOD overlapped in one
   virtual geometry mesh. `VirtualGeometryBuilder.ExtractStreams` reads LOD0 only (test `MeshLod_BuildsFromLod0Only`).
2. *Foliage lost its leaves*: alpha-tested cards have a small geometric error, so the DAG dropped whole leaves
   even up close. The scene converter builds alpha-tested renderers from source clusters only
   (`noSimplification`, as M11 terrain foliage) - which alone drew every plant with all its triangles at any
   distance (31 M plant triangles in every view, 32-34 ms). So LODGroups whose LOD0 is alpha-tested keep all
   their LODs as discrete virtual geometry LODs, like M11 terrain trees: every LOD renderer is converted and a
   `VirtualGeometryLodGroup` links them with one HLOD switch record per transition (switched where Unity's
   LODGroup switches at 1080 lines, culled below the last transition, records follow moved groups through the
   transform tracker). Converting or reverting one renderer of such a group does the whole group (test
   `FoliageLodGroup_ConvertsEveryLod_AndRevertsAsAGroup`).
3. *False terrain self-shadows* over whole sunlit hillsides: receiver culling removed the fine terrain nodes of
   a shadow split before the split requested their pages; non-resident, the tiles' coarse root fans cast instead.
   HLOD instances (terrain tiles) are no longer receiver-culled; besides, the vertex-pulled shadow raster pushes
   every caster away from the light by its LOD error (the refined group's error, an HLOD node's switch error),
   so a coarser caster never shadows the finer surface the camera draws.

**Tests**: 46 of 47 pass (`DX11_High`, empty scene; the ray-tracing test is skipped at a non-RT quality),
including the two that failed since the Enemies import. `BatchedShadowCulling_MatchesSequential` read the
per-view statistics without waiting for their async readback (it completes on an editor update, and a frame
requests one only when none is pending), so it compared stale statistics - it waits now. With the quarry
scene open the image tests pick up its lights and volume: run them on an empty scene. The Shader Graph tests
fail once after their graphs were reimported (the variants compile), then pass.

**Limitations**: the sample's plants use their atlas material on the billboard LOD too (dark leaf cards when
forced up close, in Unity and VGeo alike; tiny at the switch distance). Discrete LODs switch by projected
pixels like the rest of virtual geometry: at 1080 lines where Unity's LODGroup switches, at 540 lines earlier,
at 2160 later.

---

## Rename: UNanite → VGeo (0.14.0-preview, 2026-09-28)

"Nanite" is Epic Games' registered trademark for virtualized geometry rendering software (US reg. 7391935), so
the package is called **VGeo** from 0.14.0-preview on.

**Renamed**: namespaces (`VGeo`, `VGeo.Editor`, `VGeo.Tests`, `VGeo.Samples.QuarryScene`), assemblies
(`VGeo.Runtime`, `VGeo.Editor`, `VGeo.Tests.Editor`, the sample's), package `com.vgeo.virtualgeometry`
("VGeo Virtual Geometry"), menus **Tools/VGeo**, **GameObject/VGeo**, component menus **VGeo/...**, shader names
`Hidden/VGeo/*` and `Runtime/Resources/VGeo`, shader globals `_VGeo*`, include guards and defines `VGEO_*`
(`VGEO_HDRP`, `VGEO_URP`, `VGEO_SAMPLE_*`), the native builder `vgeo_builder.dll` / `vgeo_cli` (rebuilt from the
same sources with the same toolchain; the CLI's watertightness check gives identical numbers), the generated folder
`Assets/VGeo Generated` with the registry `VGeoShaderVariants`, player page files `StreamingAssets/VGeo`, editor
preference keys `VGeo.*`, the welcome image.

**Kept**: the data format (magic `UNVG`, version 2 - a format tag, not a name), every asset GUID (scenes, prefabs
and materials keep their references; script references are GUIDs), the GitHub repositories and local folders
(`anomal3/UNanite` private, the public `anomal3/UNanite-Demo` still ships 0.13 under the old name).

**Migrating a project**: change the manifest key to `com.vgeo.virtualgeometry`; move `Assets/UNanite Generated` to
`Assets/VGeo Generated` and rename `UNaniteShaderVariants.asset` to `VGeoShaderVariants.asset` (or generate the
variants again: **Tools/VGeo/Generate Shader Variants for Scene**); `using UNanite;` becomes `using VGeo;`. The
importers are new types, so every `.vgmesh` / `.vgterrain` / `.vgfracture` imports once more
(11 minutes for the 572 virtual geometry assets of the test project).

**Checked**: tests 46 of 47 (the ray-tracing test skipped; the first run after the rename failed 8 image tests - the
first render after every shader recompiled - and the RVT test fails in the suite but passes alone, both known);
quarry benchmark on PHRR (Play Mode, 1080p, GPU ms per view) 8.07 / 6.68 / 6.30 / 6.13 / 6.66 against 7.90 / 6.63 /
6.21 / 6.05 / 6.49 before the rename (1-2.5 %, the run-to-run spread).

---

## VGeo moves into PHRR (2026-09-28)

VGeo is no longer a package of its own: its files are the `VGeo` folder of PHRR (package id
`com.unity.render-pipelines.high-definition`), with the same assemblies (`VGeo.Runtime`, `VGeo.Editor`,
`VGeo.Tests.Editor`) and asset GUIDs. Imported from anomal3/UNanite ef6dc06 (that repository keeps the history and is
frozen). VGeo binds PHRR directly (`PhrrSunShadow`, no reflection) and runs only on PHRR; the optional stock-HDRP
patch (`HdrpPatch~`) is gone, PHRR includes `VgSunClipmap.hlsl` itself. The tests compile with the package
(no `testables` entry: HDRP's own test assemblies would come with it); the quarry sample is PHRR's sample.
Further milestones: PHRR's `PHRR~/Milestones.md`.
## URP (0.15.0-preview, 2026-09-28)

**Why**: FullUp (URP 17.4, RenderGraph only, Forward+ / Deferred+ renderers) wanted VGeo. HDRP development moved to PHRR, so
the standalone package gets URP support; stock HDRP keeps working (the HDRP changes are refactors: shared visibility-pass
helpers, the software raster taking its matrices explicitly).

**What**: builds without HDRP; URP sub-shaders (visibility raster, shadow raster with URP bias, debug view; includes per pass,
because HLSLINCLUDE blocks reach every later sub-shader); `Hidden/VGeo/URP/LitResolve` running URP's own Lit pass code
per pixel (GBuffer, forward, DepthOnly, DepthNormals); `VgWorld.Urp.cs` (render passes enqueued from beginCameraRendering,
unsafe RenderGraph passes, per-camera visibility buffers); `VG_TEXTURE_2D` variants of the classification / HZB / receiver
kernels (URP camera textures are Texture2D, HDRP's are arrays: a mismatch reads zeros - no tiles, a flat unlit image);
runtime conversion (mesh table, `VgStaticMarker`), mesh table builder, build inclusion hooks.

**Results** (FullUp level, 3532 renderers / 1.39 M triangles converted in 159 ms; editor, D3D11, one camera, 1088x612):
images match the MeshRenderers (after building small props without simplification: an 8-triangle sign panel on a wall
has a tiny geometric error and vanished from the coarse DAG levels). Draw calls 3825 -> 1737; VGeo's GPU sections
~0.6 ms per frame (visibility pass 0.37, classify 0.14, culling 0.12, resolve +0.3 in the GBuffer pass). Every shadow
split is a full culling pass (~0.06 ms on D3D11): with FullUp's shadowed point lights 36 views per frame cost 2.1 ms, so
the renderers cast the shadows there (`shadowsFromRenderers`). On this content (low-poly props) no frame-time win in the
editor yet: FullUp ships it off by default until measured in a player.

**Next**: batched culling of the splits of one light (all faces of a point light in one set of dispatches), motion vectors
of the URP resolve (TAA with moving VG instances), Simple Lit / Shader Graph resolves, URP terrain.

## M4 on URP: occlusion culling complete (PURR 0.57, 2026-12-26)

**Why**: hidden geometry should cost nothing, as in Nanite. M4 had the two phases since HDRP, but on URP it hid little: the hybrid
direct raster draws the large triangles of near walls with the material's own passes, after the visibility pass. Phase 2 did not
have their depth and brought everything behind them back in every frame. Expanded materials were not culled at all.

**What**: depth of VG's expansion (batch layer 26) and of regular opaque renderers ahead of phase 2; expanded bins culled per
cluster and recovered through a second view slot; indirect phase 2 (empty when nothing was deferred); exact sphere projection;
throttle by an estimate of the hidden clusters (`VgLodCut.FitClusterCount`: power law through the LOD levels; 57 900 estimated
against 67 900 saved in the street); a list of shaders that may be culled, others by tag. Reviewed by two independent passes
(GPU, C#); their findings (sheared bounds, float precision far from the origin, Shader Graphs with hidden vertex animation, ZTest
Less against the own early depth, stale history) are fixed.

**Results** (RTX 3060, 1080p, time between frames, medians of alternating blocks; hybrid direct raster, automatic throttle):

| Scene | off ms | on ms | clusters | M triangles |
|---|---|---|---|---|
| Street, flight (9 x 300 positions) | 6.12 | 2.71 | 69 100 -> 6 900 | 7.41 -> 0.75 |
| Street, still | 5.40 | 2.41 | 74 900 -> 7 000 | 7.98 -> 0.75 |
| Street, houses are MeshRenderers | 4.40 | 1.47 | 60 400 -> 480 | 6.46 -> 0.05 |
| Open field | 8.69 | 8.71 (without throttle +0.16) | 65 900 | 5.31 |

Gain about 0.05 ms per 1000 hidden clusters: break-even near 4000, `occlusionMinHiddenClusters` 3000 (the estimate is low).
Unity's GPU `Recorder` was useless at this load (the same 2.250 ms in unrelated passes, totals of a tenth of the frame), hence the
time between frames. Tests 75 of 75; the images are equal in still views, and in the first frame after a sudden cut or a removed
wall up to 0.07 % of the pixels change shade (recovered large-triangle clusters go through the resolve instead of their own pass).

**Next**: occlusion culling of shadow splits on URP, MSAA cameras (expansion only), measurements on real levels.
