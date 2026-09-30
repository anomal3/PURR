// PURR TAA (Runtime/PURR/PostProcess/PurrTemporalAA.cs): HDRP's temporal antialiasing (TemporalAntialiasing.hlsl, the High
// quality tier) on URP - YCoCg in a perceptual (Reinhard-weighted) space, the history sampled bicubic (5 taps) with HDRP's
// history sharpening and optional anti-ringing, the central sample filtered Blackman-Harris over the jittered 3x3
// neighbourhood, the history clipped to the neighbourhood's variance box that anti-flicker widens where the temporal
// contrast is high (flickering sub-pixel highlights keep their history) and less while the pixel moves, HDRP's history
// contrast blend and its motion-dependent blend factor, speed rejection against last frame's motion length, HDRP's
// sharpening of the result. The motion vector comes from the closest depth of the 3x3 corners (Karis 2014).
// Differences from HDRP: no alpha, no stencil exclusion, no upsampling; the 5-tap bicubic takes its fourth tap at
// (tc3.x, tc12.y) as its weight says (HDRP samples (tc3.x, tc0.y)).
#ifndef PURR_TEMPORAL_AA_INCLUDED
#define PURR_TEMPORAL_AA_INCLUDED

#define PURR_TAA_CLAMP_MAX 65472.0 // HALF_MAX minus one

TEXTURE2D_X(_PurrTaaHistory);
TEXTURE2D_X(_PurrTaaVelocityHistory);
TEXTURE2D_X(_PurrTaaMotionVectors);
TEXTURE2D_X_FLOAT(_PurrTaaDepth);

float4 _PurrTaaParams0;         // x: history sharpening, y: anti-flicker, z: speed rejection, w: temporal contrast of the full anti-flicker
float4 _PurrTaaParams1;         // x: weight of the current frame, y: central filter weight, z: sharpen strength, w: history contrast blend
float4 _PurrTaaParams2;         // x: 1 = no history (first frame, cut)
float4 _PurrTaaSize;            // xy: size, zw: 1 / size
float4 _PurrTaaFilterWeights[2]; // Blackman-Harris weights of the 8 neighbours (the order of kPurrTaaOffsets)

static const float2 kPurrTaaOffsets[8] =
{
    float2(0.0, 1.0), float2(1.0, 0.0), float2(-1.0, 0.0), float2(0.0, -1.0),
    float2(1.0, 1.0), float2(1.0, -1.0), float2(-1.0, 1.0), float2(-1.0, -1.0)
};

float3 PurrTaaFetch(TEXTURE2D_X(tex), float2 uv, float2 offset)
{
    uv = min(uv + offset * _PurrTaaSize.zw, 1.0 - _PurrTaaSize.zw);
    return SAMPLE_TEXTURE2D_X_LOD(tex, sampler_LinearClamp, uv, 0).xyz;
}

// working space: YCoCg (luma in x), perceptual = Reinhard-weighted by that luma
float3 PurrTaaToWorking(float3 rgb) { return RGBToYCoCg(rgb); }
float3 PurrTaaToOutput(float3 c) { return YCoCgToRGB(c); }
float PurrTaaLuma(float3 c) { return c.x; }
float PurrTaaPerceptualWeight(float3 c) { return rcp(PurrTaaLuma(c) + 1.0); }
float PurrTaaPerceptualInvWeight(float3 c) { return rcp(1.0 - PurrTaaLuma(c)); }

// offset of the frontmost of the pixel and its four diagonal neighbours
float2 PurrTaaClosestOffset(int2 pixel)
{
    int2 last = int2(_PurrTaaSize.xy) - 1;
    float3 closest = float3(0.0, 0.0, LOAD_TEXTURE2D_X(_PurrTaaDepth, pixel).r);
    UNITY_UNROLL
    for (int corner = 4; corner < 8; ++corner)
    {
        int2 offset = int2(kPurrTaaOffsets[corner]);
        float depth = LOAD_TEXTURE2D_X(_PurrTaaDepth, clamp(pixel + offset, 0, last)).r;
#if UNITY_REVERSED_Z
        if (depth > closest.z)
#else
        if (depth < closest.z)
#endif
            closest = float3(offset, depth);
    }
    return closest.xy;
}

float3 PurrTaaFilteredHistory(float2 uv)
{
    float3 history;
#if defined(PURR_TAA_BILINEAR_HISTORY)
    history = PurrTaaFetch(_PurrTaaHistory, uv, 0.0);
#else
    // Filmic SMAA [Jimenez 2016]: Catmull-Rom in 5 bilinear taps, c = HDRP's history sharpening
    float2 samplePos = uv * _PurrTaaSize.xy;
    float2 tc1 = floor(samplePos - 0.5) + 0.5;
    float2 f = samplePos - tc1;
    float2 f2 = f * f;
    float2 f3 = f * f2;
    const float c = _PurrTaaParams0.x;
    float2 w0 = -c * f3 + 2.0 * c * f2 - c * f;
    float2 w1 = (2.0 - c) * f3 - (3.0 - c) * f2 + 1.0;
    float2 w2 = -(2.0 - c) * f3 + (3.0 - 2.0 * c) * f2 + c * f;
    float2 w3 = c * f3 - c * f2;
    float2 w12 = w1 + w2;
    float2 tc0 = _PurrTaaSize.zw * (tc1 - 1.0);
    float2 tc3 = _PurrTaaSize.zw * (tc1 + 2.0);
    float2 tc12 = _PurrTaaSize.zw * (tc1 + w2 / w12);

    float3 s0 = PurrTaaFetch(_PurrTaaHistory, float2(tc12.x, tc0.y), 0.0);
    float3 s1 = PurrTaaFetch(_PurrTaaHistory, float2(tc0.x, tc12.y), 0.0);
    float3 s2 = PurrTaaFetch(_PurrTaaHistory, float2(tc12.x, tc12.y), 0.0);
    float3 s3 = PurrTaaFetch(_PurrTaaHistory, float2(tc3.x, tc12.y), 0.0);
    float3 s4 = PurrTaaFetch(_PurrTaaHistory, float2(tc12.x, tc3.y), 0.0);

    float cw0 = w12.x * w0.y;
    float cw1 = w0.x * w12.y;
    float cw2 = w12.x * w12.y;
    float cw3 = w3.x * w12.y;
    float cw4 = w12.x * w3.y;
    history = (s0 * cw0 + s1 * cw1 + s2 * cw2 + s3 * cw3 + s4 * cw4) * rcp(cw0 + cw1 + cw2 + cw3 + cw4);
#if defined(PURR_TAA_ANTI_RINGING)
    // the sharpened history stays within its taps: no dark outlines
    float3 tapMin = min(min(min(s0, s1), min(s2, s3)), s4);
    float3 tapMax = max(max(max(s0, s1), max(s2, s3)), s4);
    history = clamp(history, tapMin, tapMax);
#endif
#endif
    history = clamp(history, 0.0, PURR_TAA_CLAMP_MAX);
    return PurrTaaToWorking(history);
}

float PurrTaaHistoryContrast(float historyLuma, float minLuma, float maxLuma, float baseBlendFactor)
{
    float lumaContrast = max(maxLuma - minLuma, 0.0) / historyLuma;
    return saturate(baseBlendFactor * rcp(1.0 + lumaContrast));
}

// Playdead's clip towards the box centre
float3 PurrTaaClipToBox(float3 history, float3 boxMin, float3 boxMax)
{
    float3 center = 0.5 * (boxMax + boxMin);
    float3 extents = max(0.5 * (boxMax - boxMin), 1e-6);
    float3 offset = history - center;
    float3 unit = abs(offset / extents);
    float maxUnit = Max3(unit.x, unit.y, unit.z);
    return maxUnit > 1.0 ? center + offset / maxUnit : history;
}

struct PurrTaaOutput
{
    float4 color : SV_Target0;
    float4 history : SV_Target1;
#if defined(PURR_TAA_SPEED_REJECTION)
    float velocity : SV_Target2;
#endif
};

PurrTaaOutput PurrTemporalAA(float2 uv, int2 pixel)
{
    // motion of the frontmost surface around the pixel (URP's motion vectors: current minus previous uv)
    float2 closest = PurrTaaClosestOffset(pixel);
    float2 motionVector = SAMPLE_TEXTURE2D_X_LOD(_PurrTaaMotionVectors, sampler_PointClamp, uv + closest * _PurrTaaSize.zw, 0).xy;
    float2 prevUV = uv - motionVector;

    float3 history = PurrTaaFilteredHistory(prevUV);
    bool offScreen = any(abs(prevUV * 2.0 - 1.0) >= 1.0 - _PurrTaaSize.zw) || _PurrTaaParams2.x > 0.0;
    history *= PurrTaaPerceptualWeight(history);

    // neighbourhood (3x3) in the perceptual working space
    float3 central = PurrTaaToWorking(clamp(PurrTaaFetch(_BlitTexture, uv, 0.0), 0.0, PURR_TAA_CLAMP_MAX));
    central *= PurrTaaPerceptualWeight(central);
    float3 neighbours[8];
    UNITY_UNROLL
    for (int n = 0; n < 8; ++n)
    {
        float3 s = PurrTaaToWorking(PurrTaaFetch(_BlitTexture, uv, kPurrTaaOffsets[n]));
        neighbours[n] = s * PurrTaaPerceptualWeight(s);
    }

    // Blackman-Harris of the jittered samples around the pixel's unjittered centre
    float3 filtered = central * _PurrTaaParams1.y;
    UNITY_UNROLL
    for (int b = 0; b < 8; ++b)
        filtered += neighbours[b] * _PurrTaaFilterWeights[b / 4][b % 4];

    if (offScreen)
        history = filtered;

    float colorLuma = PurrTaaLuma(filtered);
    float historyLuma = PurrTaaLuma(history);
    float motionLength = length(motionVector);
    float motionPixels = motionLength * length(_PurrTaaSize.xy);

    // variance box, widened by anti-flicker where the temporal contrast is high (HDRP: VarianceNeighbourhood)
    float3 moment1 = 0.0;
    float3 moment2 = 0.0;
    UNITY_UNROLL
    for (int v = 0; v < 8; ++v)
    {
        moment1 += neighbours[v];
        moment2 += neighbours[v] * neighbours[v];
    }
    float3 average = moment1 * 0.125;
    moment1 = (moment1 + central) / 9.0;
    moment2 = (moment2 + central * central) / 9.0;
    float3 stdDev = sqrt(abs(moment2 - moment1 * moment1));

    float stdDevMultiplier = 1.5;
    float aggressiveStdDevLuma = PurrTaaLuma(stdDev) * 0.5;
    float clampedHistoryLuma = clamp(historyLuma, PurrTaaLuma(moment1) - aggressiveStdDevLuma, PurrTaaLuma(moment1) + aggressiveStdDevLuma);
    float localAntiFlicker = lerp(_PurrTaaParams0.y * 0.8, _PurrTaaParams0.y * 2.25, saturate(1.0 - 2.0 * motionPixels));
    float temporalContrast = saturate(abs(colorLuma - clampedHistoryLuma) / Max3(0.15, colorLuma, clampedHistoryLuma));
    stdDevMultiplier += lerp(0.0, localAntiFlicker, smoothstep(0.05, _PurrTaaParams0.w, temporalContrast));
    stdDevMultiplier = lerp(stdDevMultiplier, 0.75, saturate(motionPixels / 50.0));
    float3 boxMin = moment1 - stdDev * stdDevMultiplier;
    float3 boxMax = moment1 + stdDev * stdDevMultiplier;

    history = PurrTaaClipToBox(history, boxMin, boxMax);

    // HDRP's sharpening (its "low quality" mode), in linear RGB
    float sharpen = _PurrTaaParams1.z;
    if (sharpen > 0.0)
    {
        float3 linearC = PurrTaaToOutput(filtered * PurrTaaPerceptualInvWeight(filtered));
        float3 linearAvg = PurrTaaToOutput(average * PurrTaaPerceptualInvWeight(average));
        linearC = clamp(linearC + max(0.0, linearC - linearAvg) * sharpen * 3.0, 0.0, PURR_TAA_CLAMP_MAX);
        float3 sharpened = PurrTaaToWorking(linearC);
        filtered = sharpened * PurrTaaPerceptualWeight(sharpened);
    }

    // blend factor: the current frame's weight
    float blendFactor = _PurrTaaParams1.x;
#if defined(PURR_TAA_HISTORY_CONTRAST)
    blendFactor = lerp(blendFactor, PurrTaaHistoryContrast(clampedHistoryLuma, PurrTaaLuma(boxMin), PurrTaaLuma(boxMax), blendFactor), _PurrTaaParams1.w);
#endif
    blendFactor = lerp(blendFactor, saturate(2.0 * blendFactor), saturate(motionPixels / 50.0));

    float velocity = motionLength * 10.0;
#if defined(PURR_TAA_SPEED_REJECTION)
    // a pixel whose motion changed since the last frame (a disocclusion, an object passing) drops its history
    float prevVelocity = PurrTaaFetch(_PurrTaaVelocityHistory, prevUV, 0.0).x;
    float speedDiff = abs(velocity - prevVelocity) - 0.015935382; // ~40 texels at 1080p before rejecting
    float rejection = saturate(speedDiff * _PurrTaaParams0.z);
    blendFactor = lerp(blendFactor, 0.97, rejection * rejection);
#endif
    blendFactor = clamp(blendFactor, 0.03, 0.98);

    float3 result = lerp(history, filtered, blendFactor);
    result *= PurrTaaPerceptualInvWeight(result);
    result = clamp(PurrTaaToOutput(result), 0.0, PURR_TAA_CLAMP_MAX);

    PurrTaaOutput output;
    output.color = float4(result, 1.0);
    output.history = float4(result, 1.0);
#if defined(PURR_TAA_SPEED_REJECTION)
    output.velocity = velocity;
#endif
    return output;
}

#endif
