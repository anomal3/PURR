#ifndef PURR_LIT_TESSELLATION_INCLUDED
#define PURR_LIT_TESSELLATION_INCLUDED

// PURR/LitTessellation: the hull and domain stages of HDRP's LitTessellation (TessellationShare.hlsl, HDRP's
// tessellation factors) for every pass of PURR/LitTessellation. The pass includes this after its URP pass file (the
// Attributes and Varyings of the pass) and defines PurrTessVertex and PurrLitVertexFromTess (PurrLitPasses.hlsl).
// The factors come from the control points' world positions (HDRP's per-vertex tessellation factor is the material's
// _TessellationFactor here); the Phong smoothing and the displacement run in object space.
// Simplifications: no frustum culling of the triangles (back-face culling only) and no HAVE_TESSELLATION_MODIFICATION.

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GeometricTools.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Tessellation.hlsl"

#define PURR_MAX_TESSELLATION_FACTOR 64.0

// the control point: the vertex as it comes from the mesh (object space). uv1 / uv2: the lightmap UVs of the forward and
// GBuffer passes, or with PURR_MESH_UV1 / PURR_MESH_UV2 (PurrLitInput.hlsl) the whole channels; uv3 and color with
// PURR_MESH_UV3 / PURR_MESH_COLOR - interpolated like the rest for the mesh modification of the domain stage
struct PurrTessControlPoint
{
    float3 positionOS        : INTERNALTESSPOS;
    float3 normalOS          : NORMAL;
    float4 tangentOS         : TANGENT;
    float2 uv                : TEXCOORD0;
#if defined(PURR_MESH_UV1)
    float4 uv1               : TEXCOORD1;
#else
    float2 uv1               : TEXCOORD1;
#endif
#if defined(PURR_MESH_UV2)
    float4 uv2               : TEXCOORD2;
#else
    float2 uv2               : TEXCOORD2;
#endif
#if defined(PURR_MESH_UV3)
    float4 uv3               : TEXCOORD3;
#endif
#if defined(PURR_MESH_COLOR)
    float4 color             : COLOR;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

// the pass's vertex function on the interpolated control point (defined by the pass after its URP pass file)
Varyings PurrLitVertexFromTess(PurrTessControlPoint p);

struct PurrTessFactors
{
    float edge[3] : SV_TessFactor;
    float inside  : SV_InsideTessFactor;
};

// HDRP's screen-space factor: the edge's length in pixels (the triangle size) over Tessellation Triangle Size, 0..1
float2 PurrTessScreenPosition(float3 positionWS)
{
    float4 clip = TransformWorldToHClip(positionWS);
    return clip.xy / max(clip.w, 1e-4) * 0.5 * _ScreenParams.xy;
}

float PurrTessScreenEdgeFactor(float3 a, float3 b, float triangleSize)
{
    return saturate(distance(PurrTessScreenPosition(a), PurrTessScreenPosition(b)) / triangleSize);
}

// HDRP's distance factor: 1 up to Min, 0 from Max (squared in the caller)
float PurrTessDistanceFactor(float3 positionWS, float minDistance, float maxDistance)
{
    float dist = distance(positionWS, _WorldSpaceCameraPos);
    return saturate(1.0 - (dist - minDistance) / max(maxDistance - minDistance, 1e-4));
}

PurrTessFactors PurrHullConstant(InputPatch<PurrTessControlPoint, 3> patch)
{
    UNITY_SETUP_INSTANCE_ID(patch[0]);
    float3 p0 = TransformObjectToWorld(patch[0].positionOS);
    float3 p1 = TransformObjectToWorld(patch[1].positionOS);
    float3 p2 = TransformObjectToWorld(patch[2].positionOS);

    PurrTessFactors output = (PurrTessFactors)0;

    // HDRP's back-face culling: a triangle facing away from the camera gets 0 (killed); off with the epsilon at -1, and
    // double-sided materials keep theirs
#if !defined(_DOUBLESIDED_ON)
    if (_TessellationBackFaceCullEpsilon > -1.0 &&
        CullTriangleBackFaceView(p0, p1, p2, _TessellationBackFaceCullEpsilon, GetWorldSpaceNormalizeViewDir(p0), unity_WorldTransformParams.w))
        return output;
#endif

    // x: edge 1-2 (opposite vertex 0), y: edge 2-0, z: edge 0-1 (HDRP's order)
    float3 edge = float3(1.0, 1.0, 1.0);
    if (_TessellationFactorTriangleSize > 0.0)
    {
        edge *= float3(PurrTessScreenEdgeFactor(p1, p2, _TessellationFactorTriangleSize),
                       PurrTessScreenEdgeFactor(p2, p0, _TessellationFactorTriangleSize),
                       PurrTessScreenEdgeFactor(p0, p1, _TessellationFactorTriangleSize));
    }
    if (_TessellationFactorMaxDistance > 0.0)
    {
        float3 f = float3(PurrTessDistanceFactor(0.5 * (p1 + p2), _TessellationFactorMinDistance, _TessellationFactorMaxDistance),
                          PurrTessDistanceFactor(0.5 * (p2 + p0), _TessellationFactorMinDistance, _TessellationFactorMaxDistance),
                          PurrTessDistanceFactor(0.5 * (p0 + p1), _TessellationFactorMinDistance, _TessellationFactorMaxDistance));
        edge *= f * f; // squared: a perceptually smoother falloff of the vertex density (HDRP)
    }

    // below 1 has no effect and 0 kills the triangle: the factors start at 1
    edge = min(max(edge * _TessellationFactor, 1.0), PURR_MAX_TESSELLATION_FACTOR);

    output.edge[0] = edge.x;
    output.edge[1] = edge.y;
    output.edge[2] = edge.z;
    output.inside = (edge.x + edge.y + edge.z) / 3.0;
    return output;
}

// ref: http://reedbeta.com/blog/tess-quick-ref/
[domain("tri")]
[partitioning("fractional_odd")]
[outputtopology("triangle_cw")]
[outputcontrolpoints(3)]
[patchconstantfunc("PurrHullConstant")]
[maxtessfactor(64.0)]
PurrTessControlPoint PurrHull(InputPatch<PurrTessControlPoint, 3> patch, uint id : SV_OutputControlPointID)
{
    return patch[id];
}

[domain("tri")]
Varyings PurrDomain(PurrTessFactors tessFactors, const OutputPatch<PurrTessControlPoint, 3> patch, float3 baryCoords : SV_DomainLocation)
{
    UNITY_SETUP_INSTANCE_ID(patch[0]);
    PurrTessControlPoint v;
    UNITY_TRANSFER_INSTANCE_ID(patch[0], v);

    v.positionOS = patch[0].positionOS * baryCoords.x + patch[1].positionOS * baryCoords.y + patch[2].positionOS * baryCoords.z;
    v.normalOS = normalize(patch[0].normalOS * baryCoords.x + patch[1].normalOS * baryCoords.y + patch[2].normalOS * baryCoords.z);
    v.tangentOS = float4(normalize(patch[0].tangentOS.xyz * baryCoords.x + patch[1].tangentOS.xyz * baryCoords.y + patch[2].tangentOS.xyz * baryCoords.z), patch[0].tangentOS.w);
    v.uv = patch[0].uv * baryCoords.x + patch[1].uv * baryCoords.y + patch[2].uv * baryCoords.z;
    v.uv1 = patch[0].uv1 * baryCoords.x + patch[1].uv1 * baryCoords.y + patch[2].uv1 * baryCoords.z;
    v.uv2 = patch[0].uv2 * baryCoords.x + patch[1].uv2 * baryCoords.y + patch[2].uv2 * baryCoords.z;
#if defined(PURR_MESH_UV3)
    v.uv3 = patch[0].uv3 * baryCoords.x + patch[1].uv3 * baryCoords.y + patch[2].uv3 * baryCoords.z;
#endif
#if defined(PURR_MESH_COLOR)
    v.color = patch[0].color * baryCoords.x + patch[1].color * baryCoords.y + patch[2].color * baryCoords.z;
#endif

    // HDRP's Phong tessellation: the points projected on the control points' tangent planes (in object space)
#if defined(_TESSELLATION_PHONG)
    v.positionOS = PhongTessellation(v.positionOS,
                                     patch[0].positionOS, patch[1].positionOS, patch[2].positionOS,
                                     patch[0].normalOS, patch[1].normalOS, patch[2].normalOS,
                                     baryCoords, _TessellationShapeFactor);
#endif

    // the displacement by the height map along the normal (PurrDisplaceVertex, in PurrLitInput)
#if defined(_TESSELLATION_DISPLACEMENT)
    PurrDisplaceVertex(v.positionOS, v.normalOS, v.uv);
#endif

    return PurrLitVertexFromTess(v);
}

#endif
