#ifndef PHRR_GI_PROBES_INCLUDED
#define PHRR_GI_PROBES_INCLUDED

// PHRR GI (P3): probe cascades around the camera (DDGI, Majercik et al., JCGT 2019 - own implementation). Shared by the
// probe update (PhrrGIProbes.raytrace / .compute) and the lighting (PhrrGI.hlsl).
//
//   cascade c    X x Y x Z probes ((int3)_PhrrGIGrid.xyz) with spacing _PhrrGICascade[c].w around _PhrrGICascade[c].xyz (the
//                world position of probe (0,0,0)); probes live on a world-fixed lattice, the grid scrolls with the camera
//                (_PhrrGIScroll[c]: probe-index offset, storage index = (lattice index) mod grid)
//   irradiance   per probe an 8 x 8 texel block (6 x 6 octahedral interior + 1 border) of _PhrrGIIrradiance (slice c):
//                block (x + X * y, z) - irradiance E (not / PI)
//   distance     per probe a 16 x 16 block (14 x 14 + border) of _PhrrGIDistance: mean distance, mean squared distance
//   state        the irradiance's alpha (PhrrGIState): active or inside geometry (no weight), updates so far, new

#define PHRR_GI_IRR 6
#define PHRR_GI_DIST 14
#define PHRR_GI_MAX_CASCADES 4

// probe state in the irradiance alpha: inside geometry [0, 1), active [1, 2) - each plus the updates so far / 64 (the
// running mean's count, up to 63) - or new (never traced: the lookup skips it)
#define PHRR_GI_NEW 3.0
#define PHRR_GI_AGE_SCALE 64.0
#define PHRR_GI_MAX_AGE 63.0

float PhrrGIState(bool active, float updates)
{
    return (active ? 1.0 : 0.0) + min(updates, PHRR_GI_MAX_AGE) / PHRR_GI_AGE_SCALE;
}

bool PhrrGIActive(float a) { return a >= 0.99; }                 // (not new)
bool PhrrGIUsable(float a) { return a >= 0.99 && a < 1.995; }   // active: the lookup uses it
float PhrrGIAge(float a) { return round((a >= 0.99 ? a - 1.0 : a) * PHRR_GI_AGE_SCALE); } // (not new)

float4 _PhrrGIParams;                          // x: on, y: cascades, z: normal bias (x spacing), w: view bias (x spacing)
float4 _PhrrGIGrid;                            // xyz: probes per axis, w: probes per cascade (floats: set as vectors)
float4 _PhrrGICascade[PHRR_GI_MAX_CASCADES];   // xyz: world position of lattice origin of the grid's first probe, w: spacing
float4 _PhrrGIScroll[PHRR_GI_MAX_CASCADES];    // xyz: lattice index of the grid's first probe (for the mod storage)

float2 PhrrOctEncode(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 o = n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return o * 0.5 + 0.5;
}

float3 PhrrOctDecode(float2 uv)
{
    float2 f = uv * 2.0 - 1.0;
    float3 n = float3(f.x, f.y, 1.0 - abs(f.x) - abs(f.y));
    if (n.z < 0.0)
        n.xy = (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

// storage coordinate of lattice probe g: the grid sizes are powers of two (PhrrGI.cs), so the modulus is a mask (also for
// negative coordinates, two's complement)
int3 PhrrGIWrap(int3 g)
{
    return g & ((int3)_PhrrGIGrid.xyz - 1);
}

// storage index (0 .. X*Y*Z-1) of lattice probe g (integer lattice coordinates) in cascade c
int PhrrGIStorage(int c, int3 g)
{
    int3 n = (int3)_PhrrGIGrid.xyz;
    int3 s = PhrrGIWrap(g);
    return s.x + n.x * (s.y + n.y * s.z);
}

int3 PhrrGIStorageCoord(int index)
{
    uint3 n = (uint3)_PhrrGIGrid.xyz;
    uint i = (uint)index;
    return int3(i % n.x, (i / n.x) % n.y, i / (n.x * n.y));
}

// lattice coordinate of storage probe `index` of cascade c (the grid window starts at _PhrrGIScroll)
int3 PhrrGILattice(int c, int index)
{
    int3 s = PhrrGIStorageCoord(index);
    int3 first = (int3)_PhrrGIScroll[c].xyz;
    return first + PhrrGIWrap(s - first);
}

float3 PhrrGIProbePosition(int c, int3 lattice)
{
    return (float3)lattice * _PhrrGICascade[c].w;
}

int2 PhrrGIIrrBlockOf(int3 s)
{
    return int2((s.x + (int)_PhrrGIGrid.x * s.y) * (PHRR_GI_IRR + 2), s.z * (PHRR_GI_IRR + 2));
}

int2 PhrrGIDistBlockOf(int3 s)
{
    return int2((s.x + (int)_PhrrGIGrid.x * s.y) * (PHRR_GI_DIST + 2), s.z * (PHRR_GI_DIST + 2));
}

// top-left texel of a probe's block in the irradiance / distance atlas (slice = cascade)
int2 PhrrGIIrrBlock(int index)
{
    int3 s = PhrrGIStorageCoord(index);
    return int2((s.x + (int)_PhrrGIGrid.x * s.y) * (PHRR_GI_IRR + 2), s.z * (PHRR_GI_IRR + 2));
}

int2 PhrrGIDistBlock(int index)
{
    int3 s = PhrrGIStorageCoord(index);
    return int2((s.x + (int)_PhrrGIGrid.x * s.y) * (PHRR_GI_DIST + 2), s.z * (PHRR_GI_DIST + 2));
}

// spherical Fibonacci direction i of n
float3 PhrrGIFibonacci(float i, float n)
{
    const float phi = 2.39996322972865332; // golden angle
    float z = 1.0 - (2.0 * i + 1.0) / n;
    float r = sqrt(saturate(1.0 - z * z));
    float a = phi * i;
    return float3(cos(a) * r, sin(a) * r, z);
}

#endif
