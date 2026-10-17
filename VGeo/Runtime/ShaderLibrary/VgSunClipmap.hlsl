#ifndef VGEO_VG_SUN_CLIPMAP_INCLUDED
#define VGEO_VG_SUN_CLIPMAP_INCLUDED

// Sun shadow clipmap (M13b, PHRR P2; VgWorld.SunClipmap.cs): shared by VGeo's page marking (VgVsm.compute)
// and PHRR's lighting: Runtime/Lighting/Shadow/PhrrSunShadow.hlsl includes this file and
// GetDirectionalShadowAttenuation calls VgSunShadow. Self-contained on purpose: every HDRP shader that
// lights with the sun includes it, without VGeo's other headers.
//
//   level k      orthographic view along the sun, texel size t0 * 2^k, `res` x `res` texels around the
//                camera; one M13 cache entry (VgVsmEntry layout, VG_VsmEntries) per level, entries
//                firstEntry .. firstEntry + levels - 1
//   level choice the first level whose texel is at least the pixel's world footprint (x LOD bias);
//                a point outside its window or on a page that is not resident falls back to coarser levels;
//                in the top part of its level's band a point fades into the next coarser level (level blend)
//   depth        stored ordered-float keys of d = -dot(sun forward, p) * s + 0.5 (larger = nearer the sun)

#define VG_SUN_PAGE 128
#define VG_SUN_PAGE_LOG2 7
#define VG_SUN_POOL_ROW 64
#define VG_SUN_VALID (1u << 16)
#define VG_SUN_DISK_MIN 0.6       // PHRR: disk radius of the plain filter per texel of its tent radius (_VGeoSunBias.y)
#define VG_SUN_DISK_MAX 4.0       // PHRR: largest disk radius (texels); the request pass reaches this + 2 texels
#define VG_SUN_LOOKUP_MARGIN 5.0  // PHRR: texels a level's window must hold around a lookup (disk + bilinear)

struct VgSunEntry // = VgVsmEntry (VgVsm.hlsl), 192 bytes
{
    float4 viewProj[4];
    float4 anchorDepth;
    int4 window;          // xy: global texel of local (0, 0), z: resolution
    uint4 table;          // x: first slot, y: W
    float4 depth;
    float4 cullToLocal0;
    float4 cullToLocal1;
    float4 localToCull0;
    float4 localToCull1;
};

StructuredBuffer<VgSunEntry> _VGeoSunEntries;
StructuredBuffer<uint4> _VGeoSunPages;
Texture2D<uint> _VGeoSunPool;
float4 _VGeoSunParams;  // x: mode (0 off, 1 clipmap, 2 min(clipmap, HDRP cascades)), y: levels, z: first entry, w: texel size of level 0 (m)
float4 _VGeoSunCamera;  // xyz: camera position (absolute world), w: world size of a pixel per metre of depth x LOD bias
float4 _VGeoSunForward; // xyz: camera forward, w: normal offset (texels of the level)
float4 _VGeoSunBias;    // x: depth bias (texels of the level), y: filter radius (texels), z: device depth per metre (s), w: level blend band (levels)
float4 _VGeoSunSoft;    // PHRR P3 contact-hardening penumbra: x tan(sun angular radius) (0: off), y blocker search radius (m), z its level; w 1 / the pool's height (texels)

// the page pool's gathers: HDRP's point-clamp sampler in its shaders, an inline one elsewhere
#if defined(UNITY_SHADER_VARIABLES_INCLUDED)
#define VG_SUN_GATHER_SAMPLER s_point_clamp_sampler
#else
SamplerState s_VGeoSunPointClampSampler;
#define VG_SUN_GATHER_SAMPLER s_VGeoSunPointClampSampler
#endif
float4 _VGeoSunFilter;  // PHRR: x taps of the disk filter (VgSunDisk; 0: 12), y 1 / x

int VgSunMod(int a, int b) { return (int)((uint)(a + 32768 * b) % (uint)b); }
uint VgSunKey(int2 page) { return (uint)(page.x + 32768) | ((uint)(page.y + 32768) << 16); }

float VgSunOrderedFloat(uint k)
{
    return asfloat((k & 0x80000000u) != 0 ? (k & 0x7FFFFFFFu) : ~k);
}

// continuous level of a point: log2 of its pixel footprint over the finest texel (its level is the ceiling)
float VgSunLevelContinuous(float3 positionAbs)
{
    float depth = max(dot(positionAbs - _VGeoSunCamera.xyz, _VGeoSunForward.xyz), 1e-3);
    float footprint = depth * _VGeoSunCamera.w;
    return log2(max(footprint / _VGeoSunParams.w, 1e-8));
}

// level of a point by its pixel footprint (the marking pass and the lookup agree on it)
int VgSunLevelFor(float3 positionAbs)
{
    return clamp((int)ceil(VgSunLevelContinuous(positionAbs)), 0, (int)_VGeoSunParams.y - 1);
}

// continuous global texel of a point in a level (texel centres at i + 0.5)
float2 VgSunGlobalTexel(VgSunEntry e, float3 p)
{
    float4 q = float4(p, 1.0);
    float2 clip = float2(dot(e.viewProj[0], q), dot(e.viewProj[1], q));
    float res = (float)e.window.z;
    return float2(clip.x * 0.5 + 0.5, 0.5 - clip.y * 0.5) * res + (float2)e.window.xy;
}

bool VgSunInside(VgSunEntry e, float2 g, float margin)
{
    float2 l = g - (float2)e.window.xy;
    return all(l >= margin) && all(l < (float)e.window.z - margin);
}

// slot index (absolute in the pages buffer) and page of a global texel
uint VgSunSlot(VgSunEntry e, int2 texel, out int2 page)
{
    page = texel >> VG_SUN_PAGE_LOG2;
    int W = (int)e.table.y;
    return e.table.x + (uint)(VgSunMod(page.y, W) * W + VgSunMod(page.x, W));
}

bool VgSunResident(VgSunEntry e, int2 texel)
{
    int2 page;
    uint4 p = _VGeoSunPages[VgSunSlot(e, texel, page)];
    return p.y == VgSunKey(page) && (p.x & VG_SUN_VALID) != 0 && (p.x & 0xFFFFu) != 0xFFFFu;
}

// 1 = lit by the sun at this texel, receiver depth dr; missing pages count as lit
float VgSunTap(VgSunEntry e, int2 texel, float dr)
{
    int2 page;
    uint4 p = _VGeoSunPages[VgSunSlot(e, texel, page)];
    if (p.y != VgSunKey(page) || (p.x & VG_SUN_VALID) == 0)
        return 1.0;
    uint phys = p.x & 0xFFFFu;
    uint2 origin = uint2(phys % VG_SUN_POOL_ROW, phys / VG_SUN_POOL_ROW) * VG_SUN_PAGE;
    uint key = _VGeoSunPool.Load(int3(origin + (uint2)(texel - page * VG_SUN_PAGE), 0));
    if (key == 0)
        return 1.0; // no caster
    return VgSunOrderedFloat(key) > dr ? 0.0 : 1.0; // a caster nearer the sun
}

// stored key at a global texel (0: no caster or no page)
uint VgSunKeyAt(VgSunEntry e, int2 texel)
{
    int2 page;
    uint4 p = _VGeoSunPages[VgSunSlot(e, texel, page)];
    if (p.y != VgSunKey(page) || (p.x & VG_SUN_VALID) == 0)
        return 0u;
    uint phys = p.x & 0xFFFFu;
    uint2 origin = uint2(phys % VG_SUN_POOL_ROW, phys / VG_SUN_POOL_ROW) * VG_SUN_PAGE;
    return _VGeoSunPool.Load(int3(origin + (uint2)(texel - page * VG_SUN_PAGE), 0));
}

// 1 = lit for a stored key (0: no caster) and receiver depth dr
float VgSunLitKey(uint key, float dr)
{
    return key != 0u && VgSunOrderedFloat(key) > dr ? 0.0 : 1.0;
}

// PHRR: keys of the global texels t, t + (1, 0), t + (0, 1), t + (1, 1) (0: no caster or no page); one page lookup and
// one gather when the four lie in one page
uint4 VgSunKeys2x2(VgSunEntry e, int2 t)
{
    int2 local = t & (VG_SUN_PAGE - 1);
    if (any(local == VG_SUN_PAGE - 1))
        return uint4(VgSunKeyAt(e, t), VgSunKeyAt(e, t + int2(1, 0)), VgSunKeyAt(e, t + int2(0, 1)), VgSunKeyAt(e, t + int2(1, 1)));
    int2 page;
    uint4 p = _VGeoSunPages[VgSunSlot(e, t, page)];
    if (p.y != VgSunKey(page) || (p.x & VG_SUN_VALID) == 0)
        return 0u;
    uint phys = p.x & 0xFFFFu;
    // the corner the four texels share; the gather returns them as (0, 1), (1, 1), (1, 0), (0, 0)
    float2 corner = (float2)(uint2(phys % VG_SUN_POOL_ROW, phys / VG_SUN_POOL_ROW) * VG_SUN_PAGE + (uint2)local + 1u);
    uint4 k = _VGeoSunPool.GatherRed(VG_SUN_GATHER_SAMPLER, corner * float2(1.0 / (VG_SUN_POOL_ROW * VG_SUN_PAGE), _VGeoSunSoft.w));
    return k.wzxy;
}

// PHRR: one page of a level resolved for all the taps of a filter (the page table lookup - two integer modulos and a
// buffer read - once instead of per tap)
struct VgSunPageRef
{
    int2 base;     // the page's first global texel
    float2 origin; // its first texel in the pool
    bool valid;
};

VgSunPageRef VgSunPageOf(VgSunEntry e, int2 texel)
{
    VgSunPageRef r;
    int2 page;
    uint4 p = _VGeoSunPages[VgSunSlot(e, texel, page)];
    uint phys = p.x & 0xFFFFu;
    r.base = page * VG_SUN_PAGE;
    r.origin = (float2)(uint2(phys % VG_SUN_POOL_ROW, phys / VG_SUN_POOL_ROW) * VG_SUN_PAGE);
    r.valid = p.y == VgSunKey(page) && (p.x & VG_SUN_VALID) != 0;
    return r;
}

// VgSunKeys2x2 through a resolved page: one gather when the four texels lie in it
uint4 VgSunKeys2x2In(VgSunEntry e, VgSunPageRef pr, int2 t)
{
    int2 local = t - pr.base;
    if (all(local >= 0) && all(local < VG_SUN_PAGE - 1))
    {
        if (!pr.valid)
            return 0u;
        float2 corner = pr.origin + (float2)local + 1.0;
        return _VGeoSunPool.GatherRed(VG_SUN_GATHER_SAMPLER, corner * float2(1.0 / (VG_SUN_POOL_ROW * VG_SUN_PAGE), _VGeoSunSoft.w)).wzxy;
    }
    return VgSunKeys2x2(e, t);
}

// PHRR: bilinear shadow test at continuous global texel g (texel centres at i + 0.5)
float VgSunBilinear(VgSunEntry e, VgSunPageRef pr, float2 g, float dr)
{
    float2 c = g - 0.5;
    int2 t = (int2)floor(c);
    float2 f = c - (float2)t;
    uint4 k = VgSunKeys2x2In(e, pr, t);
    float4 lit = float4(VgSunLitKey(k.x, dr), VgSunLitKey(k.y, dr), VgSunLitKey(k.z, dr), VgSunLitKey(k.w, dr));
    return lerp(lerp(lit.x, lit.y, f.x), lerp(lit.z, lit.w, f.x), f.y);
}

// PHRR: disk filter of `radius` texels around global texel g - bilinear taps on a Vogel disk (tap i at sqrt((i + 0.5) / n)
// of the radius, the golden angle apart) turned by `noise` (per pixel and frame, the TAA resolves it): a smooth edge
// where the old 4 x 4 tent showed the texel grid as a staircase. A loop (one copy of the tap code in every lighting
// shader: unrolled, FXC timed out on HDRP's deferred lighting kernels)
float VgSunDisk(VgSunEntry e, float2 g, float dr, float radius, float noise)
{
    // taps by the disk's size (PURR 0.32): a narrow disk - the plain filter, sharp contact shadows - is covered by few
    // taps (4 at a texel's radius), the full count from 3 texels on (wide penumbrae). Each tap is ~0.02-0.04 ms of the
    // sun shadow pass at 1080p (RTX 3060); Bistro 1.07 -> 1.00 ms
    int maxTaps = _VGeoSunFilter.x > 0.5 ? (int)_VGeoSunFilter.x : 12;
    int taps = clamp((int)ceil(radius * (float)maxTaps / 3.0), min(4, maxTaps), maxTaps);
    float invTaps = 1.0 / (float)taps;
    float2 dir;
    sincos(noise * 6.2831853, dir.y, dir.x);
    const float2 golden = float2(-0.7373688, 0.6754903); // cos, sin of 2.39996
    VgSunPageRef pr = VgSunPageOf(e, (int2)floor(g));
    float sum = 0.0;
    [loop]
    for (int i = 0; i < taps; ++i)
    {
        sum += VgSunBilinear(e, pr, g + dir * (radius * sqrt(((float)i + 0.5) * invTaps)), dr);
        dir = float2(dir.x * golden.x - dir.y * golden.y, dir.x * golden.y + dir.y * golden.x);
    }
    return sum * invTaps;
}

// A level's lookup frame for a point: entry, texel size, normal-offset position, global texel, receiver depth;
// false when the point is outside the level's window (with `margin` texels) or its page is not resident.
bool VgSunLevel(int level, float3 positionAbs, float3 normalWS, float margin, out VgSunEntry e, out float texelSize, out float2 g, out float dr)
{
    e = _VGeoSunEntries[(int)_VGeoSunParams.z + level];
    texelSize = _VGeoSunParams.w * exp2((float)level);
    float3 p = positionAbs + normalWS * (_VGeoSunForward.w * texelSize);
    g = VgSunGlobalTexel(e, p);
    dr = dot(e.anchorDepth.xyz, p) + e.anchorDepth.w + _VGeoSunBias.x * texelSize * _VGeoSunBias.z;
    return VgSunInside(e, g, margin) && VgSunResident(e, (int2)floor(g));
}

// PHRR: blockers among the 4 x 4 texels around global texel g (four gathers): their count and summed distance along the sun
void VgSunBlockers(VgSunEntry e, float2 g, float dr, inout float sum, inout int count)
{
    int2 base = (int2)floor(g - 0.5) - 1;
    VgSunPageRef pr = VgSunPageOf(e, (int2)floor(g));
    [loop]
    for (int i = 0; i < 4; ++i)
    {
        uint4 k = VgSunKeys2x2In(e, pr, base + 2 * int2(i & 1, i >> 1));
        [unroll]
        for (int j = 0; j < 4; ++j)
        {
            float d = VgSunOrderedFloat(k[j]);
            if (k[j] != 0u && d > dr)
            {
                sum += d - dr;
                count++;
            }
        }
    }
}

// PHRR P3: contact-hardening penumbra (PCSS on the clipmap). Blockers are searched in 4 x 4 texels of the
// receiver's level (contact: small casters) and of the coarse search level (texel = half the search radius:
// casters up to `range` metres away); their mean distance along the sun gives the penumbra's half width
// (distance x tan of the sun's angular radius), filtered with a disk at the level whose texel is a third to two
// thirds of its radius (VgSunDisk). Umbra and fully lit points stop after the search.
bool VgSunSoft(float3 positionAbs, float3 normalWS, int level, VgSunEntry e, float2 g, float dr, float noise, out float visibility)
{
    visibility = 1.0;
    int levels = (int)_VGeoSunParams.y;
    float tanHalf = _VGeoSunSoft.x;
    int searchLevel = clamp((int)_VGeoSunSoft.z, level, levels - 1);
    // blockers near the receiver in its own level
    float sum = 0.0;
    int blockers = 0;
    VgSunBlockers(e, g, dr, sum, blockers);
    float s = _VGeoSunBias.z;
    float texel = _VGeoSunParams.w * exp2((float)level);
    // blockers further away, in the coarse search level
    VgSunEntry es = e;
    float ts = texel;
    float2 gs = g;
    float drs = dr;
    if (searchLevel > level && VgSunLevel(searchLevel, positionAbs, normalWS, 3.0, es, ts, gs, drs))
    {
        int nearBlockers = blockers;
        VgSunBlockers(es, gs, drs, sum, blockers);
        if (nearBlockers == 16 && blockers == 32)
        {
            visibility = 0.0; // umbra: blocked across the whole search radius
            return true;
        }
    }
    if (blockers == 0)
        return true; // no caster within reach: lit
    // penumbra half width (m) from the mean blocker distance along the sun; a disk of 0.8 of it spreads like the
    // penumbra (a uniform disk's variance is r^2 / 4, the penumbra's tent r^2 / 6)
    float halfWidth = (sum / (float)blockers) / s * tanHalf;
    float radius = 0.8 * halfWidth;
    // filter level: the disk spans 1.5 - 3 of its texels, never finer than the receiver's level
    int filterLevel = clamp((int)ceil(log2(max(radius / (3.0 * _VGeoSunParams.w), 1e-8))), level, max(searchLevel, level));
    VgSunEntry ef = e;
    float tf = texel;
    float2 gf = g;
    float drf = dr;
    if (filterLevel > level && !VgSunLevel(filterLevel, positionAbs, normalWS, VG_SUN_LOOKUP_MARGIN, ef, tf, gf, drf))
    {
        ef = e; tf = texel; gf = g; drf = dr; // coarser page missing: the receiver's level
    }
    // never sharper than the plain filter at the receiver's level; at most the texels the request pass asked pages for
    visibility = VgSunDisk(ef, gf, drf, clamp(radius / tf, VG_SUN_DISK_MIN * _VGeoSunBias.y * texel / tf, VG_SUN_DISK_MAX), noise);
    return true;
}

// Visibility from `level`, or from the next coarser level with a resident page; false when there is none.
bool VgSunLookupFrom(int level, float3 positionAbs, float3 normalWS, bool filtered, float noise, out float visibility)
{
    visibility = 1.0;
    int levels = (int)_VGeoSunParams.y;
    for (; level < levels; ++level)
    {
        VgSunEntry e;
        float texelSize, dr;
        float2 g;
        if (!VgSunLevel(level, positionAbs, normalWS, VG_SUN_LOOKUP_MARGIN, e, texelSize, g, dr))
            continue;
        if (!filtered)
        {
            visibility = VgSunTap(e, (int2)floor(g), dr);
            return true;
        }
        // (nested, not &&: HLSL evaluates every operand - the blocker search ran per pixel with soft shadows off too)
        if (_VGeoSunSoft.x > 0.0)
        {
            if (VgSunSoft(positionAbs, normalWS, level, e, g, dr, noise, visibility))
                return true;
        }
        visibility = VgSunDisk(e, g, dr, VG_SUN_DISK_MIN * _VGeoSunBias.y, noise);
        return true;
    }
    return false;
}

// Sun visibility (1 = lit) of an absolute world position with its (light-facing) normal; false when
// the clipmap has no resident page for it (the caller keeps HDRP's own cascades). `filtered`: disk
// filter (VgSunDisk), else one tap (volumetric fog: HDRP's DIRECTIONAL_SHADOW_ULTRA_LOW contexts).
// PHRR: level blend - in the top `band` of its level's range (continuous level lc in (level - 1, level]) a
// filtered lookup fades into the next coarser level, reaching it where the point changes level: a surface the
// camera approaches or leaves no longer pops from the soft, coarse texels to the sharp ones (penumbra width,
// texel grid, the casters' texel LOD). The request pass already asks for the next coarser level of every pixel.
bool VgSunShadowImpl(float3 positionAbs, float3 normalWS, bool filtered, float noise, out float visibility)
{
    visibility = 1.0;
    if (_VGeoSunParams.x < 0.5)
        return false;
    int levels = (int)_VGeoSunParams.y;
    float lc = VgSunLevelContinuous(positionAbs);
    int level = clamp((int)ceil(lc), 0, levels - 1);
    float band = _VGeoSunBias.w;
    float a = filtered && band > 0.0 && level + 1 < levels ? saturate((lc - (float)level + band) / band) : 0.0;
    a = a * a * (3.0 - 2.0 * a);
    // one lookup, two in the band (a loop keeps one copy of the lookup code in every lighting shader)
    float sum = 0.0, weight = 0.0;
    int count = a > 0.0 ? 2 : 1;
    [loop]
    for (int i = 0; i < count; ++i)
    {
        float w = i == 0 ? 1.0 - a : a;
        float v;
        if (w > 0.0) // (nested, not &&: HLSL evaluates every operand)
        {
            if (VgSunLookupFrom(level + i, positionAbs, normalWS, filtered, noise, v))
            {
                sum += w * v;
                weight += w;
            }
        }
    }
    if (weight <= 0.0)
        return false;
    visibility = sum / weight;
    return true;
}

// noise: 0..1 per pixel and frame (HDRP: InterleavedGradientNoise of the pixel and the TAA frame) turns the filter disk
bool VgSunShadow(float3 positionAbs, float3 normalWS, float noise, out float visibility)
{
    return VgSunShadowImpl(positionAbs, normalWS, true, noise, visibility);
}

bool VgSunShadowPoint(float3 positionAbs, float3 normalWS, out float visibility)
{
    return VgSunShadowImpl(positionAbs, normalWS, false, 0.0, visibility);
}

#endif
