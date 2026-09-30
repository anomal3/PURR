#ifndef PURR_GI_RAY_INCLUDED
#define PURR_GI_RAY_INCLUDED

// PURR GI (P3): payload of the rays PURR GI traces against its own acceleration structure (PurrGI.cs). The closest-hit
// shader of the scene's hit material (Hidden/PURR/GIHit, pass "PurrGI") fills it; shadow rays skip it and only the miss
// shader writes (hitT < 0: nothing in the way).
struct PurrGIPayload
{
    float3 albedo;   // surface colour at the hit (coarse mip of the base colour map x base colour)
    float hitT;      // distance to the hit, < 0: missed
    float3 normalWS; // shading normal at the hit, facing the ray's origin side it was hit from
    uint frontFace;  // 1: the ray hit the triangle's front face
};

#endif
