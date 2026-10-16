#ifndef VGEO_VG_URP_PULLED_INCLUDED
#define VGEO_VG_URP_PULLED_INCLUDED

// M-D pulled passes of hand-written URP shaders (URP Lit, Simple Lit, Unlit and shaders built the same
// way), the counterpart of VgPulled.hlsl for Shader Graphs: included by generated VG variants
// (VgShaderVariantGenerator.PatchUrpPass) at the end of every pass. The generator adds, per pass, a
// vertex entry VgPulledVert that decodes the vertex of SV_VertexID (frame record << 7 | vertex in
// cluster, VgCull.compute Expand) with VgUrpPullVertex and fills the pass's own vertex input struct
// field by field from its semantics, then calls the pass's vertex function. Object matrices are the
// VG instance's (VgPulledSetup.hlsl). Like Unity's com.unity.virtualmesh, the expansion arena then
// carries only indices: no vertex is decoded and written per frame.

#include "VgFormat.hlsl"
StructuredBuffer<VgMeshGpu> VG_Meshes;
StructuredBuffer<VgInstanceGpu> VG_Instances;
ByteAddressBuffer VG_PagePool;
StructuredBuffer<uint4> VG_ShadowRecords;

#define VG_NO_ATTRIBUTES_MESH // VgAttributes() builds HDRP's AttributesMesh: not used here
#include "VgAttributes.hlsl"

struct VgPulledAttributes
{
    uint vertexID : SV_VertexID;
    uint instanceID : SV_InstanceID;
};

// The decoded vertex of a pulled index, with its VG instance (selects the object matrices) and the
// sources of the pass's input semantics as float4s.
struct VgUrpPulledVertex
{
    uint instance;
    float4 position; // POSITION, w 1
    float4 normal;   // NORMAL, w 0
    float4 tangent;  // TANGENT
    float4 uv0;      // TEXCOORD0..3
    float4 uv1;
    float4 uv2;
    float4 uv3;
    float4 color;    // COLOR
};

VgUrpPulledVertex VgUrpPullVertex(VgPulledAttributes input)
{
    uint4 vis = VG_ShadowRecords[input.vertexID >> 7];
    VgInstanceGpu inst = VG_Instances[vis.x];
    VgMeshGpu mesh = VG_Meshes[inst.meshIndex];
    VgCluster c = VgLoadCluster(VG_PagePool, vis.y, vis.z);
    VgVertex v = VgDecodeVertex(VG_PagePool, c, input.vertexID & 127u, mesh);

    VgUrpPulledVertex o;
    o.instance = vis.x;
    float3 p = v.position;
    if (inst.flags & VG_INSTANCE_DENSITY_LOD)
        p *= VgDensityLodScale(inst); // M11 density LOD (VgFormat.hlsl)
    o.position = float4(p, 1.0);
    o.normal = float4(v.normal, 0.0);
    o.tangent = v.tangent;
    o.uv0 = float4(v.uv0, v.uv0zw_uv1zw.xy);
    // like Unity's lightmap convention, meshes without a second UV set read uv0
    o.uv1 = float4((mesh.meshFlags & VG_MESH_HAS_UV1) ? v.uv1 : v.uv0, v.uv0zw_uv1zw.zw);
    o.uv2 = v.uv2;
    o.uv3 = v.uv3;
    o.color = float4(v.color & 0xFF, (v.color >> 8) & 0xFF, (v.color >> 16) & 0xFF, v.color >> 24) / 255.0;

#if defined(UNITY_STEREO_INSTANCING_ENABLED) && defined(UNITY_DOTS_INSTANCING_ENABLED)
    g_VgStereoEye = input.instanceID & 1u; // VgPulledSetup.hlsl: the eye of instanced stereo draws
#endif
    return o;
}

#endif
