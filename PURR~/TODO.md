# PURR — backlog

* PURR/Lit: the HDRP Lit features not in it yet (UV sets and planar / triplanar mapping, height map, bent / object-space
  normals, material types, coat, specular occlusion modes, refraction, geometric specular AA); Shader Graph: a PURR
  Lit target (HDRP-style master stack) or URP's Lit target with the same outputs.
* Detail normal in the DepthNormals pass (SSAO's normals): URP's DepthNormals pass is reused without the detail map.
* The HDRP fork's features still to port (U5 in `Milestones.md`): shadows first (sun clipmap, contact shadows, HBAO),
  screen probes, depth of field, fog, reflections, anti-flicker.
* PURR GI's lookup runs per pixel at full resolution (the HDRP fork resolves at half resolution): measure, then decide.
* The café's lamps (CafeLook) in the test project; the café interior's sky leak (PHRR's TODO) applies here too.
* Brightness calibration against the HDRP fork's café frames (same EV100 multiplier, same fitted ACES, the same grading and
  vignette): PURR is +0.4-0.5 EV brighter in sunlight and +0.5-0.9 EV in the shade (with HBAO). Suspects: the sky's
  radiance on PURR GI's rays (URP's default reflection cubemap and its mips against HDRP's sky cubemap), HDRP Lit's
  Disney diffuse against URP's Lambert, HDRP's multi-bounce / specular occlusion from AO. Needs an HDRP reference render
  of the same pose with GI off (the HDRP branch of UNaniteUnity or a copy of the HDRP fork's project).

