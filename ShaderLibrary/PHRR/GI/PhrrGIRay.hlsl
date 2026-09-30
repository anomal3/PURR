#ifndef PHRR_GI_RAY_INCLUDED
#define PHRR_GI_RAY_INCLUDED

// PHRR GI (P3): payload of the rays PHRR GI traces against its own acceleration structure (PhrrGI.cs). The closest-hit
// shader of the scene's hit material (Hidden/PHRR/GIHit, pass "PhrrGI") fills it; shadow rays skip it and only the miss
// shader writes (hitT < 0: nothing in the way).
struct PhrrGIPayload
{
    float3 albedo;   // surface colour at the hit (coarse mip of the base colour map x base colour)
    float hitT;      // distance to the hit, < 0: missed
    float3 normalWS; // shading normal at the hit, facing the ray's origin side it was hit from
    uint frontFace;  // 1: the ray hit the triangle's front face
};

#endif
