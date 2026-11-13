#ifndef PURR_GRASS_COMMON_INCLUDED
#define PURR_GRASS_COMMON_INCLUDED

// PURR Grass blades (PurrGrass.cs, PurrGrassGenerate.compute): no mesh - every blade is built here from SV_VertexID and
// SV_InstanceID out of _PurrGrassBlades. A blade is a strip of quads along a quadratic Bezier curve from the root to the
// tip (near LOD: several segments, far LOD: one, i.e. a triangle), the tip leans by the blade's curvature, the wind (a
// travelling gust noise plus a per-blade sway) and the interaction map (pressed grass lies down towards the push and
// stands up again over the recovery time).

struct PurrGrassBlade
{
    float3 position;
    float height;
    float width;
    float yaw;
    float variation;
    uint normalPacked;
};

StructuredBuffer<PurrGrassBlade> _PurrGrassBlades;

float4 _PurrGrassShape;     // x curvature, y segments, z interaction strength, w shading normal towards the ground
float4 _PurrGrassWind;      // xy direction, z strength, w speed
float4 _PurrGrassWind2;     // x gust scale (1 / metres), y sway, z sway frequency, -
float4 _PurrGrassBaseColor;
float4 _PurrGrassTipColor;
float4 _PurrGrassDryColor;
float4 _PurrGrassSurface;   // x translucency, y smoothness, z root occlusion, w dry amount
float4 _PurrGrassDry;       // x dry patch scale (1 / metres), y colour variation, z colour map on, -
float4 _PurrGrassArea;      // area origin xz, 1 / area size xz
TEXTURE2D(_PurrGrassColorMap);
SAMPLER(sampler_PurrGrassColorMap);

// Interaction map (global, PurrGrassInteraction.cs)
TEXTURE2D(_PurrGrassInteraction);
float4 _PurrGrassInteractionParams; // origin xz, 1 / size, on

float PurrGrassHash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float PurrGrassNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(PurrGrassHash(i), PurrGrassHash(i + float2(1.0, 0.0)), u.x),
                lerp(PurrGrassHash(i + float2(0.0, 1.0)), PurrGrassHash(i + float2(1.0, 1.0)), u.x), u.y);
}

float2 PurrGrassWindOffset(float3 root, float variation, float time)
{
    float2 direction = _PurrGrassWind.xy;
    float2 p = (root.xz - direction * time * _PurrGrassWind.w) * _PurrGrassWind2.x;
    float gust = PurrGrassNoise(p) * 0.7 + PurrGrassNoise(p * 2.37 + 17.0) * 0.3;
    float strength = _PurrGrassWind.z * (0.2 + 1.6 * gust * gust);
    float sway = sin(time * _PurrGrassWind2.z * (0.8 + 0.4 * variation) + variation * 6.2831853 + dot(root.xz, direction) * 0.7) * _PurrGrassWind2.y;
    float2 across = float2(-direction.y, direction.x);
    return direction * (strength + sway) + across * sway * (variation - 0.5);
}

float2 PurrGrassPush(float3 root, float height)
{
    if (_PurrGrassInteractionParams.w < 0.5 || _PurrGrassShape.z <= 0.0)
        return 0.0;
    float2 uv = (root.xz - _PurrGrassInteractionParams.xy) * _PurrGrassInteractionParams.z;
    if (any(uv <= 0.0) || any(uv >= 1.0))
        return 0.0;
    float4 pressed = SAMPLE_TEXTURE2D_LOD(_PurrGrassInteraction, sampler_LinearClamp, uv, 0);
    float below = saturate((root.y + height - pressed.z) / max(height * 0.5, 1e-3)); // the presser is not above the tip
    float2 edge = saturate(min(uv, 1.0 - uv) * 12.0);
    return pressed.xy * below * edge.x * edge.y * _PurrGrassShape.z;
}

struct PurrGrassVertex
{
    float3 positionWS;
    float3 normalWS;
    float3 groundNormalWS;
    float3 rootWS;
    float t;          // 0 root .. 1 tip
    float variation;
};

PurrGrassVertex PurrGrassBuildVertex(uint vertexID, uint instanceID, float time)
{
    PurrGrassBlade blade = _PurrGrassBlades[instanceID];
    uint segments = max((uint)_PurrGrassShape.y, 1u);
    uint quad = vertexID / 6u;
    uint corner = vertexID - quad * 6u;
    // corners (row, side): (0,0) (0,1) (1,0) (1,0) (0,1) (1,1)
    uint row = quad + ((corner == 2u || corner == 3u || corner == 5u) ? 1u : 0u);
    float side = (corner == 1u || corner == 4u || corner == 5u) ? 1.0 : 0.0;
    float t = (float)row / (float)segments;

    float s, c;
    sincos(blade.yaw, s, c);
    float3 facing = float3(c, 0.0, s);
    float3 sideAxis = float3(-s, 0.0, c);

    float2 lean = facing.xz * _PurrGrassShape.x + PurrGrassWindOffset(blade.position, blade.variation, time);
    float2 push = PurrGrassPush(blade.position, blade.height);
    float pushAmount = saturate(length(push));
    if (pushAmount > 1e-4)
        lean = lerp(lean, push / pushAmount * 4.0, pushAmount);

    float3 up = float3(0.0, 1.0, 0.0);
    float3 tipDirection = normalize(float3(lean.x, 1.0, lean.y));
    float3 p0 = blade.position;
    float3 p1 = p0 + normalize(lerp(up, tipDirection, 0.3 + 0.5 * pushAmount)) * (blade.height * 0.5);
    float3 p2 = p0 + tipDirection * blade.height;

    float it = 1.0 - t;
    float3 position = it * it * p0 + 2.0 * it * t * p1 + t * t * p2;
    float3 tangent = normalize(2.0 * it * (p1 - p0) + 2.0 * t * (p2 - p1) + 1e-5);
    float width = blade.width * (1.0 - t * t * 0.3) * (1.0 - t * 0.7) * (row == segments ? 0.0 : 1.0);
    position += sideAxis * ((side - 0.5) * width);

    float3 normal = normalize(cross(tangent, sideAxis));
    normal = normalize(normal + sideAxis * ((side - 0.5) * 0.8)); // a rounded blade

    float2 groundXZ = float2(f16tof32(blade.normalPacked & 0xFFFFu), f16tof32(blade.normalPacked >> 16));

    PurrGrassVertex output;
    output.positionWS = position;
    output.normalWS = normal;
    output.groundNormalWS = float3(groundXZ.x, sqrt(saturate(1.0 - dot(groundXZ, groundXZ))), groundXZ.y);
    output.rootWS = blade.position;
    output.t = t;
    output.variation = blade.variation;
    return output;
}

half3 PurrGrassAlbedo(float3 rootWS, float t, float variation)
{
    half3 albedo = lerp(_PurrGrassBaseColor.rgb, _PurrGrassTipColor.rgb, saturate(t));
    float dryNoise = PurrGrassNoise(rootWS.xz * _PurrGrassDry.x) * 0.75 + PurrGrassNoise(rootWS.xz * _PurrGrassDry.x * 3.1 + 7.0) * 0.25;
    float dry = smoothstep(1.0 - _PurrGrassSurface.w, 1.0 - _PurrGrassSurface.w + 0.25, dryNoise + (variation - 0.5) * 0.2);
    dry *= step(1e-3, _PurrGrassSurface.w);
    albedo = lerp(albedo, _PurrGrassDryColor.rgb * lerp(0.8, 1.0, t), dry);
    albedo *= 1.0 + (variation - 0.5) * _PurrGrassDry.y;
    if (_PurrGrassDry.z > 0.5)
    {
        float2 uv = (rootWS.xz - _PurrGrassArea.xy) * _PurrGrassArea.zw;
        albedo *= SAMPLE_TEXTURE2D(_PurrGrassColorMap, sampler_PurrGrassColorMap, uv).rgb;
    }
    albedo *= lerp(1.0 - _PurrGrassSurface.z, 1.0, saturate(t * 1.6));
    return albedo;
}

#endif
