# PHRR on URP

**PHRR - Proper High-Resolution Render**, now on Unity's Universal Render Pipeline 17.4.0 (Unity 6000.4). The HDRP
fork of PHRR (`anomal3/PHRR`) stays as the source its features are copied from; Unity no longer adds features to
HDRP, so this fork is where PHRR continues.

* Keeps the package id `com.unity.render-pipelines.universal`: add it as a local package
  (`"com.unity.render-pipelines.universal": "file:<path to this folder>"`) and URP content keeps working.
* **PHRR/Lit** - the main lit shader, HDRP Lit's material on URP: Base Map, Mask Map (metallic, ambient occlusion,
  detail mask, smoothness), Normal Map, Detail Map, emission, surface options, double-sided normal modes; the same
  property names and keywords as HDRP's Lit, so HDRP materials switch over as they are
  (Tools > PHRR > Convert Materials to PHRR Lit, also for URP Lit materials).
* Plan and progress: `PHRR~/Milestones.md`; backlog: `PHRR~/TODO.md`.

URP code: Unity Technologies, Unity Companion License (`LICENSE.md`).
