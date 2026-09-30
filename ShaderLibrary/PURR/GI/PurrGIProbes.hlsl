#ifndef PURR_GI_PROBES_INCLUDED
#define PURR_GI_PROBES_INCLUDED

// PURR GI (P3): probe cascades around the camera (DDGI, Majercik et al., JCGT 2019 - own implementation). Shared by the
// probe update (PurrGIProbes.raytrace / .compute) and the lighting (PurrGI.hlsl).
//
//   cascade c    X x Y x Z probes ((int3)_PurrGIGrid.xyz) with spacing _PurrGICascade[c].w around _PurrGICascade[c].xyz (the
//                world position of probe (0,0,0)); probes live on a world-fixed lattice, the grid scrolls with the camera
//                (_PurrGIScroll[c]: probe-index offset, storage index = (lattice index) mod grid)
//   irradiance   per probe an 8 x 8 texel block (6 x 6 octahedral interior + 1 border) of _PurrGIIrradiance (slice c):
//                block (x + X * y, z) - irradiance E (not / PI)
//   distance     per probe a 16 x 16 block (14 x 14 + border) of _PurrGIDistance: mean distance, mean squared distance
//   state        the irradiance's alpha (PurrGIState): active or inside geometry (no weight), updates so far, new

#define PURR_GI_IRR 6
#define PURR_GI_DIST 14
#define PURR_GI_MAX_CASCADES 4

// probe state in the irradiance alpha: inside geometry [0, 1), active [1, 2) - each plus the updates so far / 64 (the
// running mean's count, up to 63) - or new (never traced: the lookup skips it)
#define PURR_GI_NEW 3.0
#define PURR_GI_AGE_SCALE 64.0
#define PURR_GI_MAX_AGE 63.0

float PurrGIState(bool active, float updates)
{
    return (active ? 1.0 : 0.0) + min(updates, PURR_GI_MAX_AGE) / PURR_GI_AGE_SCALE;
}

bool PurrGIActive(float a) { return a >= 0.99; }                 // (not new)
bool PurrGIUsable(float a) { return a >= 0.99 && a < 1.995; }   // active: the lookup uses it
float PurrGIAge(float a) { return round((a >= 0.99 ? a - 1.0 : a) * PURR_GI_AGE_SCALE); } // (not new)

float4 _PurrGIParams;                          // x: on, y: cascades, z: normal bias (x spacing), w: view bias (x spacing)
float4 _PurrGIGrid;                            // xyz: probes per axis, w: probes per cascade (floats: set as vectors)
float4 _PurrGICascade[PURR_GI_MAX_CASCADES];   // xyz: world position of lattice origin of the grid's first probe, w: spacing
float4 _PurrGIScroll[PURR_GI_MAX_CASCADES];    // xyz: lattice index of the grid's first probe (for the mod storage)

float2 PurrOctEncode(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 o = n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return o * 0.5 + 0.5;
}

float3 PurrOctDecode(float2 uv)
{
    float2 f = uv * 2.0 - 1.0;
    float3 n = float3(f.x, f.y, 1.0 - abs(f.x) - abs(f.y));
    if (n.z < 0.0)
        n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

// storage coordinate of lattice probe g: the grid sizes are powers of two (PurrGI.cs), so the modulus is a mask (also for
// negative coordinates, two's complement)
int3 PurrGIWrap(int3 g)
{
    return g & ((int3)_PurrGIGrid.xyz - 1);
}

// storage index (0 .. X*Y*Z-1) of lattice probe g (integer lattice coordinates) in cascade c
int PurrGIStorage(int c, int3 g)
{
    int3 n = (int3)_PurrGIGrid.xyz;
    int3 s = PurrGIWrap(g);
    return s.x + n.x * (s.y + n.y * s.z);
}

int3 PurrGIStorageCoord(int index)
{
    uint3 n = (uint3)_PurrGIGrid.xyz;
    uint i = (uint)index;
    return int3(i % n.x, (i / n.x) % n.y, i / (n.x * n.y));
}

// lattice coordinate of storage probe `index` of cascade c (the grid window starts at _PurrGIScroll)
int3 PurrGILattice(int c, int index)
{
    int3 s = PurrGIStorageCoord(index);
    int3 first = (int3)_PurrGIScroll[c].xyz;
    return first + PurrGIWrap(s - first);
}

float3 PurrGIProbePosition(int c, int3 lattice)
{
    return (float3)lattice * _PurrGICascade[c].w;
}

int2 PurrGIIrrBlockOf(int3 s)
{
    return int2((s.x + (int)_PurrGIGrid.x * s.y) * (PURR_GI_IRR + 2), s.z * (PURR_GI_IRR + 2));
}

int2 PurrGIDistBlockOf(int3 s)
{
    return int2((s.x + (int)_PurrGIGrid.x * s.y) * (PURR_GI_DIST + 2), s.z * (PURR_GI_DIST + 2));
}

// top-left texel of a probe's block in the irradiance / distance atlas (slice = cascade)
int2 PurrGIIrrBlock(int index)
{
    int3 s = PurrGIStorageCoord(index);
    return int2((s.x + (int)_PurrGIGrid.x * s.y) * (PURR_GI_IRR + 2), s.z * (PURR_GI_IRR + 2));
}

int2 PurrGIDistBlock(int index)
{
    int3 s = PurrGIStorageCoord(index);
    return int2((s.x + (int)_PurrGIGrid.x * s.y) * (PURR_GI_DIST + 2), s.z * (PURR_GI_DIST + 2));
}

// spherical Fibonacci direction i of n
float3 PurrGIFibonacci(float i, float n)
{
    const float phi = 2.39996322972865332; // golden angle
    float z = 1.0 - (2.0 * i + 1.0) / n;
    float r = sqrt(saturate(1.0 - z * z));
    float a = phi * i;
    return float3(cos(a) * r, sin(a) * r, z);
}

#endif
