// PURR GI at half resolution for the opaque lighting (Runtime/PURR/GI/PurrGIScreenPass.cs, the HDRP fork's PhrrGIScreen):
// the resolved pixels around this one (each the top-left pixel of its 2 x 2 block) weighted bilinearly and by depth and
// normal similarity. False where they do not match (edges, thin parts, transparent surfaces): the caller looks the probes
// up itself. reflectionValid: the rough reflection's radiance came from the resolve too.
#ifndef PURR_GI_SCREEN_INCLUDED
#define PURR_GI_SCREEN_INCLUDED

TEXTURE2D(_PurrGIScreenDiffuse); // rgb: irradiance / PI, a: linear depth (0: none)
TEXTURE2D(_PurrGIScreenRefl);    // rgb: rough reflection radiance, a: 1 = valid
TEXTURE2D(_PurrGIScreenNormal);  // octahedral normal, 0..1
float4 _PurrGIScreenParams;      // x: 1 = on for this camera, yz: last half-resolution pixel, w: 1 = debug view of the matches

bool PurrGIScreen(uint2 positionSS, float linearDepth, float3 normalWS, out float3 diffuse, out float3 reflection, out bool reflectionValid)
{
    diffuse = 0.0;
    reflection = 0.0;
    reflectionValid = false;
    if (_PurrGIScreenParams.x < 0.5)
        return false;
    uint2 h0 = positionSS >> 1;
    float2 f = float2((positionSS.x & 1u) ? 0.5 : 0.0, (positionSS.y & 1u) ? 0.5 : 0.0);
    uint2 last = (uint2)_PurrGIScreenParams.yz;
    float3 d = 0.0, r = 0.0;
    float wd = 0.0, wr = 0.0;
    // the best of the four by depth alone (relaxed: within 10 % of the depth, facing the same hemisphere) - silhouettes and
    // thin parts take their closest resolved neighbour instead of the per-pixel lookup: a fragment that misses makes its
    // whole wave run the lookup (the quarry's rocks: ~4 ms of the opaque pass at 1080p)
    float bestScore = 0.0;
    float3 bestD = 0.0, bestR = 0.0;
    float bestRValid = 0.0;
    [unroll]
    for (uint i = 0u; i < 4u; ++i)
    {
        float2 o = float2(i & 1u, i >> 1u);
        float2 bw2 = lerp(1.0 - f, f, o);
        float bw = bw2.x * bw2.y;
        uint2 h = min(h0 + (uint2)o, last);
        float4 a = LOAD_TEXTURE2D(_PurrGIScreenDiffuse, h);
        float4 b = LOAD_TEXTURE2D(_PurrGIScreenRefl, h);
        float3 n = UnpackNormalOctQuadEncode(LOAD_TEXTURE2D(_PurrGIScreenNormal, h).xy * 2.0 - 1.0);
        float dz = abs(a.w - linearDepth) / max(linearDepth, 1e-3);
        float nd = saturate(dot(n, normalWS));
        // within 4 % of the depth, cos^2 of the normals (normal-mapped neighbours differ a little: GI is smooth enough);
        // a.w = 0: no GI resolved there
        float w = a.w > 0.0 ? bw * saturate(1.0 - dz * 25.0) * nd * nd : 0.0;
        float score = a.w > 0.0 && nd > 0.0 ? saturate(1.0 - dz * 10.0) * (0.25 + nd) : 0.0;
        if (score > bestScore)
        {
            bestScore = score;
            bestD = a.rgb;
            bestR = b.rgb;
            bestRValid = b.a;
        }
        d += w * a.rgb;
        wd += w;
        r += w * b.a * b.rgb;
        wr += w * b.a;
    }
    if (wd < 0.3)
    {
        if (bestScore <= 0.0)
            return false;
        diffuse = bestD;
        reflectionValid = bestRValid > 0.5;
        reflection = reflectionValid ? bestR : 0.0;
        return true;
    }
    diffuse = d / wd;
    reflectionValid = wr >= 0.3 || bestRValid > 0.5;
    reflection = wr >= 0.3 ? r / wr : bestR;
    return true;
}

#endif
