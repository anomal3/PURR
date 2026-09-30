#ifndef PHRR_GI_UPDATE_INCLUDED
#define PHRR_GI_UPDATE_INCLUDED

// PHRR GI (P3): the probes updated this frame, shared by the probe rays (PhrrGIRays.compute) and the blends
// (PhrrGIProbes.compute). The probes of all cascades are rows of one dispatch: cascade c owns rows
// [_PhrrGIRanges[c].x, _PhrrGIRanges[c].x + _PhrrGIRanges[c].y), from position _PhrrGIRanges[c].z of its update order on.

int4 _PhrrGIUpdate;                        // x: cascade (ResetMoved), y: rows (PresentIrradiance), w: rays per probe
int4 _PhrrGIRanges[PHRR_GI_MAX_CASCADES];  // x: first row, y: rows, z: first position in the update order (unused cascades: x = a huge row), w: 1 = interleaved order

// storage probe at position k of a cascade's update order: the grid in bit-reversed Morton order, so that the probes of
// one frame form a regular sub-lattice spread over the whole grid and the 8 probes around a point update in 8 different
// frames of a cycle. The storage order updated a contiguous slab of the grid per frame: every probe around a wall stepped
// in the same frame, and GI-lit surfaces changed in visible patches once per cycle.
int PhrrGIOrder(int k)
{
    uint3 n = (uint3)_PhrrGIGrid.xyz;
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

void PhrrGIRow(int row, out int c, out int storage)
{
    c = 0;
    [unroll]
    for (int k = 1; k < PHRR_GI_MAX_CASCADES; ++k)
        if (row >= _PhrrGIRanges[k].x)
            c = k;
    int position = (_PhrrGIRanges[c].z + row - _PhrrGIRanges[c].x) % (int)_PhrrGIGrid.w;
    storage = _PhrrGIRanges[c].w != 0 ? PhrrGIOrder(position) : position;
}

#endif
