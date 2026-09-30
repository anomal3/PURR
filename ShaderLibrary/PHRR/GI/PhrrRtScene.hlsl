#ifndef PHRR_RT_SCENE_INCLUDED
#define PHRR_RT_SCENE_INCLUDED

// PHRR ray tracing scene (PhrrRtScene.cs) for inline ray queries: the including compute shader declares
// `#pragma require inlineraytracing` and binds the scene with PhrrRtScene.Bind. Hits return the surface a shading step
// needs - distance, normal facing the ray, albedo (base map at a chosen mip x base colour), emission; alpha-tested
// geometry is non-opaque and tested against its base map's alpha at the finest mip.

#define PHRR_RT_DOUBLE_SIDED 1u
#define PHRR_RT_ALPHA_TEST 2u

RaytracingAccelerationStructure _PhrrRtScene;
StructuredBuffer<uint3> _PhrrRtVertices;   // x: octahedral normal (2 x snorm16), yz: uv0 (float bits)
StructuredBuffer<uint> _PhrrRtIndices;     // per geometry, vertex indices relative to the geometry's first vertex
StructuredBuffer<uint4> _PhrrRtGeometries; // x: first vertex, y: first index, z: material, w: flags
StructuredBuffer<uint> _PhrrRtInstances;   // InstanceID() -> geometry
StructuredBuffer<float4> _PhrrRtMaterials; // 4 per material: base colour (a: albedo slice), map st, emission (a: slice, < 0: none), x: alpha cutoff, y: base alpha
Texture2DArray<float4> _PhrrRtAlbedo;      // base / emission maps at 128 x 128 with mips (slice 0: white)
#ifndef UNITY_SHADER_VARIABLES_INCLUDED
SamplerState s_trilinear_repeat_sampler;   // HDRP's ShaderVariables.hlsl declares it
#endif

struct PhrrRtHit
{
    float t;
    float3 normalWS;  // facing the side the ray came from
    float3 albedo;
    float3 emission;
    bool frontFace;   // false: the back of a single-sided surface (inside geometry)
};

float3 PhrrRtDecodeNormal(uint p)
{
    float2 f = float2((float)((int)(p << 16) >> 16), (float)((int)p >> 16)) / 32767.0;
    float3 n = float3(f.x, f.y, 1.0 - abs(f.x) - abs(f.y));
    if (n.z < 0.0)
        n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

// geometry record and the three vertex indices of primitive `prim` of instance `instanceID`
void PhrrRtTriangle(uint instanceID, uint prim, out uint4 geo, out uint3 vi)
{
    geo = _PhrrRtGeometries[_PhrrRtInstances[instanceID]];
    uint i = geo.y + prim * 3u;
    vi = uint3(_PhrrRtIndices[i], _PhrrRtIndices[i + 1u], _PhrrRtIndices[i + 2u]) + geo.x;
}

float2 PhrrRtUv(uint3 vi, float3 b)
{
    return asfloat(_PhrrRtVertices[vi.x].yz) * b.x + asfloat(_PhrrRtVertices[vi.y].yz) * b.y + asfloat(_PhrrRtVertices[vi.z].yz) * b.z;
}

float3 PhrrRtBary(float2 bc)
{
    return float3(1.0 - bc.x - bc.y, bc.x, bc.y);
}

// alpha test of a candidate hit on non-opaque (alpha-tested) geometry
bool PhrrRtAlphaPass(uint instanceID, uint prim, float2 bc)
{
    uint4 geo;
    uint3 vi;
    PhrrRtTriangle(instanceID, prim, geo, vi);
    if ((geo.w & PHRR_RT_ALPHA_TEST) == 0u)
        return true;
    uint m = geo.z * 4u;
    float4 base = _PhrrRtMaterials[m];
    float4 st = _PhrrRtMaterials[m + 1u];
    float4 extra = _PhrrRtMaterials[m + 3u];
    float2 uv = PhrrRtUv(vi, PhrrRtBary(bc)) * st.xy + st.zw;
    float alpha = _PhrrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uv, base.a), 0.0).a * extra.y;
    return alpha >= extra.x;
}

// closest hit along a ray; albedoMip: mip of the 128 x 128 base map (GI: a coarse average, reflections: by footprint);
// rayFlags: e.g. RAY_FLAG_CULL_BACK_FACING_TRIANGLES (single-sided geometry is built with triangle culling, double-sided
// geometry never culls)
bool PhrrRtTraceClosest(float3 origin, float3 direction, float tMin, float tMax, float albedoMip, uint rayFlags, out PhrrRtHit hit)
{
    hit = (PhrrRtHit)0;
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = tMin;
    ray.TMax = tMax;
    RayQuery<RAY_FLAG_NONE> q;
    q.TraceRayInline(_PhrrRtScene, rayFlags, 0xFF, ray);
    while (q.Proceed())
    {
        if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE &&
            PhrrRtAlphaPass(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT)
        return false;

    uint4 geo;
    uint3 vi;
    PhrrRtTriangle(q.CommittedInstanceID(), q.CommittedPrimitiveIndex(), geo, vi);
    float3 b = PhrrRtBary(q.CommittedTriangleBarycentrics());
    uint3 v0 = _PhrrRtVertices[vi.x], v1 = _PhrrRtVertices[vi.y], v2 = _PhrrRtVertices[vi.z];
    float3 n = PhrrRtDecodeNormal(v0.x) * b.x + PhrrRtDecodeNormal(v1.x) * b.y + PhrrRtDecodeNormal(v2.x) * b.z;
    float2 uv = asfloat(v0.yz) * b.x + asfloat(v1.yz) * b.y + asfloat(v2.yz) * b.z;
    // object -> world normal: the inverse transpose, as a row vector times world-to-object
    float3 nW = normalize(mul(n, (float3x3)q.CommittedWorldToObject3x4()));
    bool front = q.CommittedTriangleFrontFace();
    hit.t = q.CommittedRayT();
    hit.normalWS = front ? nW : -nW;
    hit.frontFace = front || (geo.w & PHRR_RT_DOUBLE_SIDED) != 0u;

    uint m = geo.z * 4u;
    float4 base = _PhrrRtMaterials[m];
    float4 st = _PhrrRtMaterials[m + 1u];
    float4 emission = _PhrrRtMaterials[m + 2u];
    float2 uvm = uv * st.xy + st.zw;
    hit.albedo = base.rgb * _PhrrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uvm, base.a), albedoMip).rgb;
    hit.emission = emission.rgb;
    if (emission.a >= 0.0)
        hit.emission *= _PhrrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uvm, emission.a), albedoMip).rgb;
    return true;
}

bool PhrrRtTraceClosest(float3 origin, float3 direction, float tMin, float tMax, float albedoMip, out PhrrRtHit hit)
{
    return PhrrRtTraceClosest(origin, direction, tMin, tMax, albedoMip, RAY_FLAG_NONE, hit);
}

// anything between origin + tMin and origin + tMax (shadow rays)
bool PhrrRtOccluded(float3 origin, float3 direction, float tMin, float tMax)
{
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = tMin;
    ray.TMax = tMax;
    RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
    q.TraceRayInline(_PhrrRtScene, RAY_FLAG_NONE, 0xFF, ray);
    while (q.Proceed())
    {
        if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE &&
            PhrrRtAlphaPass(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    return q.CommittedStatus() == COMMITTED_TRIANGLE_HIT;
}

#endif
