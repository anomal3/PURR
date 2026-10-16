#ifndef PURR_GI_SCREEN_PROBES_INCLUDED
#define PURR_GI_SCREEN_PROBES_INCLUDED

// PURR GI screen probes (PurrGIScreenProbes.compute, the HDRP fork's PhrrGIScreenProbes): shared by the trace and the
// half-resolution resolve (PurrGIScreen.compute).
//   geo      float4: probe position (world), linear depth (0: no probe - sky)
//   normal   float4: xy the surface normal at the probe (octahedral, PurrSPNormalOf), z frames accumulated so far, w the
//            harmonic mean distance of its rays' hits (m: how enclosed the probe is - under an awning 0.5, in the open 10+)
//   sh       3 texels per probe (x * 3 + channel): L1 SH of the incoming radiance per colour channel (L00, L1-1, L10, L11)

#define PURR_SP_Y0 0.282095
#define PURR_SP_Y1 0.488603

float4 _PurrSPGrid; // xy: probes, z: tile size (pixels), w: 1 = the spatial filter compares hit distances

float4 PurrSPPackNormal(float3 n, float count, float hitDistance)
{
    return float4(PackNormalOctQuadEncode(n), count, hitDistance);
}

float3 PurrSPNormalOf(float4 nrm)
{
    return UnpackNormalOctQuadEncode(nrm.xy);
}

// how well probe (geo, nrm) stands for a surface point at `positionWS` with normal `n`: on its plane (within 3 % of the
// depth + 3 cm) and facing the same way (cos^2); 0 for no probe
float PurrSPSimilarity(float4 geo, float4 nrm, float3 positionWS, float3 n, float linearDepth)
{
    if (geo.w <= 0.0)
        return 0.0;
    float3 pn = PurrSPNormalOf(nrm);
    float plane = abs(dot(pn, positionWS - geo.xyz));
    float wPlane = saturate(1.0 - plane / (0.03 * linearDepth + 0.03));
    float wNormal = saturate(dot(pn, n));
    return wPlane * wNormal * wNormal;
}

// how alike two probes' surroundings are: the ratio of their rays' mean hit distances (1 within a factor of 1.4, 0 beyond
// 4) - a probe under an awning (0.5 m) takes nothing from one in the sunlit street beside it (8 m) although both are on
// the same wall; Lumen's screen probe filter rejects neighbours by their hit distances for the same reason
float PurrSPEnvironment(float hitA, float hitB)
{
    float r = abs(log2(max(hitA, 0.01) / max(hitB, 0.01)));
    return saturate(1.0 - (r - 0.5) / 1.5);
}

// irradiance / PI for normal n from the L1 radiance coefficients (per channel: L00, L1-1, L10, L11) - the probes'
// convention (the cosine lobe's band factors PI and 2 PI / 3, divided by PI)
float3 PurrSPIrradiance(float4 r, float4 g, float4 b, float3 n)
{
    float4 basis = float4(PURR_SP_Y0, (2.0 / 3.0) * PURR_SP_Y1 * n.y, (2.0 / 3.0) * PURR_SP_Y1 * n.z, (2.0 / 3.0) * PURR_SP_Y1 * n.x);
    return max(float3(dot(r, basis), dot(g, basis), dot(b, basis)), 0.0);
}

#endif
