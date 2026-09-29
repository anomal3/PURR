# PHRR on URP — backlog

* PHRR/Lit: the HDRP Lit features not in it yet (UV sets and planar / triplanar mapping, height map, bent / object-space
  normals, material types, coat, specular occlusion modes, refraction, geometric specular AA); Shader Graph: a PHRR
  Lit target (HDRP-style master stack) or URP's Lit target with the same outputs.
* Detail normal in the DepthNormals pass (SSAO's normals): URP's DepthNormals pass is reused without the detail map.
* Exposure / physical light units (U2), then the Bistro (U3), VGeo (U4), PHRR's lighting (U5): `Milestones.md`.
