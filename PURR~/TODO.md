# PURR — backlog

* PURR/Lit: the HDRP Lit features not in it yet (UV sets and planar / triplanar mapping, height map, bent / object-space
  normals, material types, coat, specular occlusion modes, refraction, geometric specular AA); Shader Graph: a PURR
  Lit target (HDRP-style master stack) or URP's Lit target with the same outputs.
* Detail normal in the DepthNormals pass (SSAO's normals): URP's DepthNormals pass is reused without the detail map.
* The HDRP fork's features still to port (U5 in `Milestones.md`): shadows first (sun clipmap, contact shadows, HBAO),
  screen probes, depth of field, fog, reflections, anti-flicker.
* PURR GI's lookup runs per pixel at full resolution (the HDRP fork resolves at half resolution): measure, then decide.
* The café's lamps (CafeLook) in the test project; the café interior's sky leak (PHRR's TODO) applies here too.
