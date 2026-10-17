#ifndef PURR_RT_SCENE_INCLUDED
#define PURR_RT_SCENE_INCLUDED

// PURR ray tracing scene (PurrRtScene.cs) for inline ray queries: the including compute shader declares
// `#pragma require inlineraytracing` and binds the scene with PurrRtScene.Bind. Hits return the surface a shading step
// needs - distance, normal facing the ray, albedo (base map at a chosen mip x base colour), emission; alpha-tested
// geometry is non-opaque and tested against its base map's alpha at the finest mip.

#define PURR_RT_DOUBLE_SIDED 1u
#define PURR_RT_ALPHA_TEST 2u

RaytracingAccelerationStructure _PurrRtScene;
StructuredBuffer<uint3> _PurrRtVertices;   // x: octahedral normal (2 x snorm16), yz: uv0 (float bits)
StructuredBuffer<uint> _PurrRtIndices;     // per geometry, vertex indices relative to the geometry's first vertex
StructuredBuffer<uint4> _PurrRtGeometries; // x: first vertex, y: first index, z: material, w: flags
StructuredBuffer<uint> _PurrRtInstances;   // InstanceID() -> geometry
StructuredBuffer<float4> _PurrRtMaterials; // 4 per material: base colour (a: albedo slice), map st, emission (a: slice, < 0: none), x: alpha cutoff, y: base alpha
Texture2DArray<float4> _PurrRtAlbedo;      // base / emission maps at 128 x 128 with mips (slice 0: white)
#ifndef UNITY_SHADER_VARIABLES_INCLUDED
SamplerState s_trilinear_repeat_sampler;   // HDRP's ShaderVariables.hlsl declares it
#endif

struct PurrRtHit
{
    float t;
    float3 normalWS;  // facing the side the ray came from
    float3 albedo;
    float3 emission;
    bool frontFace;   // false: the back of a single-sided surface (inside geometry)
};

float3 PurrRtDecodeNormal(uint p)
{
    float2 f = float2((float)((int)(p << 16) >> 16), (float)((int)p >> 16)) / 32767.0;
    float3 n = float3(f.x, f.y, 1.0 - abs(f.x) - abs(f.y));
    if (n.z < 0.0)
        n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

// geometry record and the three vertex indices of primitive `prim` of instance `instanceID`
void PurrRtTriangle(uint instanceID, uint prim, out uint4 geo, out uint3 vi)
{
    geo = _PurrRtGeometries[_PurrRtInstances[instanceID]];
    uint i = geo.y + prim * 3u;
    vi = uint3(_PurrRtIndices[i], _PurrRtIndices[i + 1u], _PurrRtIndices[i + 2u]) + geo.x;
}

float2 PurrRtUv(uint3 vi, float3 b)
{
    return asfloat(_PurrRtVertices[vi.x].yz) * b.x + asfloat(_PurrRtVertices[vi.y].yz) * b.y + asfloat(_PurrRtVertices[vi.z].yz) * b.z;
}

float3 PurrRtBary(float2 bc)
{
    return float3(1.0 - bc.x - bc.y, bc.x, bc.y);
}

// alpha test of a candidate hit on non-opaque (alpha-tested) geometry
bool PurrRtAlphaPass(uint instanceID, uint prim, float2 bc)
{
    uint4 geo;
    uint3 vi;
    PurrRtTriangle(instanceID, prim, geo, vi);
    if ((geo.w & PURR_RT_ALPHA_TEST) == 0u)
        return true;
    uint m = geo.z * 4u;
    float4 base = _PurrRtMaterials[m];
    float4 st = _PurrRtMaterials[m + 1u];
    float4 extra = _PurrRtMaterials[m + 3u];
    float2 uv = PurrRtUv(vi, PurrRtBary(bc)) * st.xy + st.zw;
    float alpha = _PurrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uv, base.a), 0.0).a * extra.y;
    return alpha >= extra.x;
}

// closest hit along a ray; albedoMip: mip of the 128 x 128 base map (GI: a coarse average, reflections: by footprint);
// rayFlags: e.g. RAY_FLAG_CULL_BACK_FACING_TRIANGLES (single-sided geometry is built with triangle culling, double-sided
// geometry never culls)
bool PurrRtTraceClosest(float3 origin, float3 direction, float tMin, float tMax, float albedoMip, uint rayFlags, out PurrRtHit hit)
{
    hit = (PurrRtHit)0;
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = tMin;
    ray.TMax = tMax;
    RayQuery<RAY_FLAG_NONE> q;
    q.TraceRayInline(_PurrRtScene, rayFlags, 0xFF, ray);
    while (q.Proceed())
    {
        if (q.CandidateType() == CANDIDATE_NON_OPAQUE_TRIANGLE &&
            PurrRtAlphaPass(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT)
        return false;

    uint4 geo;
    uint3 vi;
    PurrRtTriangle(q.CommittedInstanceID(), q.CommittedPrimitiveIndex(), geo, vi);
    float3 b = PurrRtBary(q.CommittedTriangleBarycentrics());
    uint3 v0 = _PurrRtVertices[vi.x], v1 = _PurrRtVertices[vi.y], v2 = _PurrRtVertices[vi.z];
    float3 n = PurrRtDecodeNormal(v0.x) * b.x + PurrRtDecodeNormal(v1.x) * b.y + PurrRtDecodeNormal(v2.x) * b.z;
    float2 uv = asfloat(v0.yz) * b.x + asfloat(v1.yz) * b.y + asfloat(v2.yz) * b.z;
    // object -> world normal: the inverse transpose, as a row vector times world-to-object
    float3 nW = normalize(mul(n, (float3x3)q.CommittedWorldToObject3x4()));
    bool front = q.CommittedTriangleFrontFace();
    hit.t = q.CommittedRayT();
    hit.normalWS = front ? nW : -nW;
    hit.frontFace = front || (geo.w & PURR_RT_DOUBLE_SIDED) != 0u;

    uint m = geo.z * 4u;
    float4 base = _PurrRtMaterials[m];
    float4 st = _PurrRtMaterials[m + 1u];
    float4 emission = _PurrRtMaterials[m + 2u];
    float2 uvm = uv * st.xy + st.zw;
    hit.albedo = base.rgb * _PurrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uvm, base.a), albedoMip).rgb;
    hit.emission = emission.rgb;
    if (emission.a >= 0.0)
        hit.emission *= _PurrRtAlbedo.SampleLevel(s_trilinear_repeat_sampler, float3(uvm, emission.a), albedoMip).rgb;
    return true;
}

bool PurrRtTraceClosest(float3 origin, float3 direction, float tMin, float tMax, float albedoMip, out PurrRtHit hit)
{
    return PurrRtTraceClosest(origin, direction, tMin, tMax, albedoMip, RAY_FLAG_NONE, hit);
}

#define PURR_RT_PROXY 4u

// anything between origin + tMin and origin + tMax (shadow rays). Every candidate comes to the loop (RAY_FLAG_FORCE_NON_OPAQUE;
// geometry is built opaque for the closest-hit rays of GI and reflections): the back faces of single-sided proxies
// (PurrRtScene.GeometryFlags.Proxy, VGeo's coarse cuts) are skipped - a ray that starts under the proxy of the surface it
// leaves (VGeo's terrain over the dunes' hollows) passes through it; the occluders it meets after are hit from the front.
// (Hardware back-face culling on the proxies instead hung the GPU in the Bistro.)
bool PurrRtOccluded(float3 origin, float3 direction, float tMin, float tMax, out float hitT)
{
    hitT = 0.0;
    RayDesc ray;
    ray.Origin = origin;
    ray.Direction = direction;
    ray.TMin = tMin;
    ray.TMax = tMax;
    RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH | RAY_FLAG_FORCE_NON_OPAQUE> q;
    q.TraceRayInline(_PurrRtScene, RAY_FLAG_NONE, 0xFF, ray);
    while (q.Proceed())
    {
        if (q.CandidateType() != CANDIDATE_NON_OPAQUE_TRIANGLE)
            continue;
        uint4 geo;
        uint3 vi;
        PurrRtTriangle(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), geo, vi);
        if (!q.CandidateTriangleFrontFace() && (geo.w & (PURR_RT_PROXY | PURR_RT_DOUBLE_SIDED)) == PURR_RT_PROXY)
            continue;
        if (PurrRtAlphaPass(q.CandidateInstanceID(), q.CandidatePrimitiveIndex(), q.CandidateTriangleBarycentrics()))
            q.CommitNonOpaqueTriangleHit();
    }
    if (q.CommittedStatus() != COMMITTED_TRIANGLE_HIT)
        return false;
    hitT = q.CommittedRayT(); // the first hit found (not necessarily the closest)
    return true;
}

bool PurrRtOccluded(float3 origin, float3 direction, float tMin, float tMax)
{
    float hitT;
    return PurrRtOccluded(origin, direction, tMin, tMax, hitT);
}

#endif
