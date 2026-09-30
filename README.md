# PURR - Proper Universal-Resolution Render

**PURR**: a fork of Unity's Universal Render Pipeline 17.4.0 (Unity 6000.4) and the successor of
**PHRR - Proper High-Resolution Render**, the HDRP fork (`anomal3/PHRR`). Unity no longer adds features to HDRP, so
PHRR's features are ported here, together with what URP lacks.

* Keeps the package id `com.unity.render-pipelines.universal`: add it as a local package in place of URP
  (`"com.unity.render-pipelines.universal": "file:<path to this folder>"`) and URP content keeps working.
* **PURR/Lit** - the main lit shader, HDRP Lit's material on URP: Base Map, Mask Map (metallic, ambient occlusion,
  detail mask, smoothness), Normal Map, Detail Map, emission, surface options, double-sided normal modes; the same
  property names and keywords as HDRP's Lit, so HDRP materials switch over as they are
  (Tools > PURR > Convert Materials to PURR Lit, also for URP Lit materials).
* Physical light units and camera exposure (volume component **PURR/Exposure**), **PURR GI** (ray-traced probes,
  **PURR/Global Illumination**), **VGeo** virtual geometry (folder `VGeo`).
* Plan and progress: `PURR~/Milestones.md`; backlog: `PURR~/TODO.md`.

URP code: Unity Technologies, Unity Companion License (`LICENSE.md`). VGeo: `VGeo/NOTICE.md`.
