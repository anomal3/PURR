#ifndef PURR_GI_UPDATE_INCLUDED
#define PURR_GI_UPDATE_INCLUDED

// PURR GI (P3): the probes updated this frame, shared by the probe rays (PurrGIRays.compute) and the blends
// (PurrGIProbes.compute). The probes of all cascades are rows of one dispatch: cascade c owns rows
// [_PurrGIRanges[c].x, _PurrGIRanges[c].x + _PurrGIRanges[c].y), from position _PurrGIRanges[c].z of its update order on.

int4 _PurrGIUpdate;                        // x: cascade (ResetMoved), y: rows (PresentIrradiance), z: frame (rays, blends), w: rays per probe
int _PurrGIDecorrelated;                   // 1: every probe turns its rays by a rotation of its own (Decorrelated Rays)
int4 _PurrGIRanges[PURR_GI_MAX_CASCADES];  // x: first row, y: rows, z: first position in the update order (unused cascades: x = a huge row), w: 1 = interleaved order

// storage probe at position k of a cascade's update order: the grid in bit-reversed Morton order, so that the probes of
// one frame form a regular sub-lattice spread over the whole grid and the 8 probes around a point update in 8 different
// frames of a cycle. The storage order updated a contiguous slab of the grid per frame: every probe around a wall stepped
// in the same frame, and GI-lit surfaces changed in visible patches once per cycle.
int PurrGIOrder(int k)
{
    uint3 n = (uint3)_PurrGIGrid.xyz;
    uint3 bits = uint3(firstbithigh(n.x), firstbithigh(n.y), firstbithigh(n.z));
    uint total = bits.x + bits.y + bits.z;
    uint m = reversebits((uint)k) >> (32u - total);
    uint3 g = 0;
    uint3 used = 0;
    uint i = 0;
    [loop]
    while (i < total)
    {
        if (used.x < bits.x) { g.x |= ((m >> i) & 1u) << used.x; used.x++; i++; }
        if (i < total && used.y < bits.y) { g.y |= ((m >> i) & 1u) << used.y; used.y++; i++; }
        if (i < total && used.z < bits.z) { g.z |= ((m >> i) & 1u) << used.z; used.z++; i++; }
    }
    return (int)(g.x + n.x * (g.y + n.y * g.z));
}

uint PurrGIHash(uint v)
{
    uint state = v * 747796405u + 2891336453u; // PCG
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

// The rotation of a probe's ray directions this frame (dir = mul(rotation, Fibonacci direction)): the frame's random
// rotation, and with Decorrelated Rays a probe's own on top (a uniform random rotation hashed from the probe and the frame,
// Shoemake's quaternion). With one rotation for all the probes of a frame the probes around a point (updated in the same
// frame) sampled the same directions and shared their errors; with their own rotations the lookup's trilinear blend
// averages independent errors. (The Bistro café's slow +-5 % "breathing" with a still camera is the few rays' noise that
// the hysteresis integrates - more rays and a higher hysteresis reduce it, not this.)
float3x3 PurrGIRayRotation(float3x3 frameRotation, int c, int storage)
{
    if (_PurrGIDecorrelated == 0)
        return frameRotation;
    uint h = PurrGIHash((uint)storage * 4u + (uint)c + PurrGIHash((uint)_PurrGIUpdate.z));
    float u1 = (float)(PurrGIHash(h) >> 8) * (1.0 / 16777216.0);
    float u2 = (float)(PurrGIHash(h + 1u) >> 8) * (1.0 / 16777216.0);
    float u3 = (float)(PurrGIHash(h + 2u) >> 8) * (1.0 / 16777216.0);
    float a = sqrt(1.0 - u1), b = sqrt(u1);
    float4 q = float4(a * sin(TWO_PI * u2), a * cos(TWO_PI * u2), b * sin(TWO_PI * u3), b * cos(TWO_PI * u3)); // x, y, z, w
    float3x3 probe = float3x3(
        1.0 - 2.0 * (q.y * q.y + q.z * q.z), 2.0 * (q.x * q.y - q.z * q.w), 2.0 * (q.x * q.z + q.y * q.w),
        2.0 * (q.x * q.y + q.z * q.w), 1.0 - 2.0 * (q.x * q.x + q.z * q.z), 2.0 * (q.y * q.z - q.x * q.w),
        2.0 * (q.x * q.z - q.y * q.w), 2.0 * (q.y * q.z + q.x * q.w), 1.0 - 2.0 * (q.x * q.x + q.y * q.y));
    return mul(frameRotation, probe);
}

void PurrGIRow(int row, out int c, out int storage)
{
    c = 0;
    [unroll]
    for (int k = 1; k < PURR_GI_MAX_CASCADES; ++k)
        if (row >= _PurrGIRanges[k].x)
            c = k;
    int position = (_PurrGIRanges[c].z + row - _PurrGIRanges[c].x) % (int)_PurrGIGrid.w;
    storage = _PurrGIRanges[c].w != 0 ? PurrGIOrder(position) : position;
}

#endif
