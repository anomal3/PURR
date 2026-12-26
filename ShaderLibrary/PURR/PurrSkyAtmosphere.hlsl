#ifndef PURR_SKY_ATMOSPHERE_INCLUDED
#define PURR_SKY_ATMOSPHERE_INCLUDED

// PURR/Skybox Physical's atmosphere (Shaders/PURR/PurrSkyboxPhysical.shader; its table: Resources/PurrSky.compute, kernel
// Atmosphere): the light an Earth-like atmosphere scatters into a view ray, for a sun of illuminance 1. The includer declares
// the material's properties first (_RayleighScattering ... _Altitude: a material's constant buffer or a compute shader's globals).

#define PURR_RG 6360000.0
#define PURR_RT 6460000.0
#define PURR_SKY_STEPS 24

// the camera's distance from the planet's centre
float PurrSkyCameraRadius() { return PURR_RG + max(_Altitude, 1.0); }

// zenith cosine of the horizon from radius r (rays below it meet the ground)
float PurrSkyHorizon(float r) { return -sqrt(max((r - PURR_RG) * (r + PURR_RG), 0.0)) / r; }

// distances of a ray from radius r at zenith cosine mu to the ground (mu below the horizon) and to the top of the atmosphere
float PurrSkyGroundDistance(float r, float mu)
{
    float b = r * mu;
    return -b - sqrt(max(b * b - (r - PURR_RG) * (r + PURR_RG), 0.0));
}

float PurrSkyTopDistance(float r, float mu)
{
    float b = r * mu;
    return -b + sqrt(max(b * b - (r - PURR_RT) * (r + PURR_RT), 0.0));
}

// Schüler's approximation of the Chapman function: optical depth in scale heights of an exponential layer along a ray
// from altitude h (scale heights) at zenith cosine coschi to space; X = the planet's radius in scale heights
float PurrChapmanDepth(float X, float h, float coschi)
{
    float c = sqrt(X + h);
    if (coschi >= 0.0)
        return c / (c * coschi + 1.0) * exp(-h);
    float x0 = sqrt(1.0 - coschi * coschi) * (X + h);
    float c0 = sqrt(x0);
    return 2.0 * c0 * exp(X - x0) - c / (1.0 - c * coschi) * exp(-h);
}

// the sun's transmittance from a point at radius r (sun at zenith cosine mu there)
float3 PurrSunTransmittance(float r, float mu)
{
    float h = max(r - PURR_RG, 0.0);
    float sinZ2 = saturate(1.0 - mu * mu);
    if (mu < 0.0 && r * r * sinZ2 < PURR_RG * PURR_RG)
        return 0.0; // the planet is in the way
    float3 betaR = _RayleighScattering.rgb * 1e-6;
    float betaM = (_MieScattering + _MieAbsorption) * 1e-6;
    float3 tau = betaR * _RayleighHeight * PurrChapmanDepth(PURR_RG / _RayleighHeight, h / _RayleighHeight, mu)
               + betaM * _MieHeight * PurrChapmanDepth(PURR_RG / _MieHeight, h / _MieHeight, mu)
               + _OzoneAbsorption.rgb * 1e-6 * 15000.0 * rsqrt(mu * mu + 0.01); // the ozone layer's column, slanted
    return exp(-tau);
}

// The ground's irradiance: the sun's, and the sky's in two-stream terms - about half of what the atmosphere takes out of the
// sun's beam comes down as skylight: mu T + mu (1 - T) / 2
float3 PurrGroundIrradiance(float mu, float3 T) { return max(mu, 0.0) * 0.5 * (1.0 + T); }

// Light scattered more than once: the mean radiance around a point - the skylight of the upper hemisphere and the ground's of
// the lower one -, scattered on isotropically. In closed form from the same two-stream terms, fitted to Hillaire's 2020 multiple
// scattering: the sky's light on the ground within 5 % of it from 20 degrees of sun up, over grass and over snow, 25 % at sunset. (It was a fixed 0.2 of the sun's light:
// 2 to 10 times too little, the blue most - the clear sky a quarter too dark, over snow by almost half.)
float3 PurrSkyMultipleScattering(float mu)
{
    float3 T = PurrSunTransmittance(PURR_RG, mu);
    float up = 0.5 * (mu + sqrt(mu * mu + 0.0004)) * saturate(1.0 + mu / 0.12); // the twilight: the air above still in the sun
    return up * (1.15 * (1.0 - T) + _GroundAlbedo.rgb * (1.0 + T)) / (4.0 * PI);
}

float PurrRayleighPhase(float c) { return 3.0 / (16.0 * PI) * (1.0 + c * c); }

float PurrMiePhase(float c, float g) // Cornette-Shanks
{
    float g2 = g * g;
    return 3.0 / (8.0 * PI) * (1.0 - g2) * (1.0 + c * c) / ((2.0 + g2) * pow(max(1.0 + g2 - 2.0 * g * c, 1e-4), 1.5));
}

// What the atmosphere scatters into a ray from the camera, without the phase functions of the first scattering (they vary
// fastest across the sky, the rest is smooth: the table holds these), and the ray's transmittance
struct PurrSkyScattering
{
    float3 rayleigh;
    float3 mie;
    float3 multiple;
    float3 transmittance;
};

PurrSkyScattering PurrSkyMarch(float3 d, float3 sun, bool ground)
{
    float r0 = PurrSkyCameraRadius();
    float3 o = float3(0.0, r0, 0.0);
    float tMax = ground ? PurrSkyGroundDistance(r0, d.y) : PurrSkyTopDistance(r0, d.y);
    float3 betaR = _RayleighScattering.rgb * 1e-6;
    float betaMs = _MieScattering * 1e-6, betaMe = (_MieScattering + _MieAbsorption) * 1e-6;
    float3 betaO = _OzoneAbsorption.rgb * 1e-6;

    PurrSkyScattering s;
    s.rayleigh = 0.0;
    s.mie = 0.0;
    s.multiple = 0.0;
    s.transmittance = 1.0;
    float tPrev = 0.0;
    [loop]
    for (int i = 0; i < PURR_SKY_STEPS; ++i)
    {
        // samples denser near the camera (the haze towards the horizon)
        float u = (i + 1.0) / PURR_SKY_STEPS;
        float t = tMax * u * u;
        float dt = t - tPrev;
        float3 p = o + d * (0.5 * (t + tPrev));
        tPrev = t;
        float r = length(p);
        float h = r - PURR_RG;
        float dR = exp(-h / _RayleighHeight), dM = exp(-h / _MieHeight);
        float dO = max(0.0, 1.0 - abs(h - 25000.0) / 15000.0);
        float3 scatterR = betaR * dR;
        float scatterM = betaMs * dM;
        float3 extinction = scatterR + betaMe * dM + betaO * dO;
        float mu = dot(p / r, sun);
        float3 stepT = exp(-extinction * dt);
        float3 weight = s.transmittance * (1.0 - stepT) / max(extinction, 1e-12);
        float3 sunLight = weight * PurrSunTransmittance(r, mu);
        s.rayleigh += sunLight * scatterR;
        s.mie += sunLight * scatterM;
        s.multiple += weight * (scatterR + scatterM) * PurrSkyMultipleScattering(mu);
        s.transmittance *= stepT;
    }
    return s;
}

// The table: x the azimuth from the sun's (the light is even in it: its cosine), y the zenith cosine, denser towards the
// horizon where the ray's length changes fastest; slices 0 .. 2 the sky, 3 .. 5 the ground (no filtering across the horizon):
// rgb = Rayleigh, Mie, multiple, a = the transmittance's r, g, b
#define PURR_SKY_TABLE_WIDTH 64
#define PURR_SKY_TABLE_HEIGHT 128

float2 PurrSkyTableUV(float3 d, float3 sun, float horizon, bool ground)
{
    float2 x = float2(0.0, 0.0);
    float len = dot(d.xz, d.xz) * dot(sun.xz, sun.xz);
    x.x = len > 1e-12 ? 0.5 + 0.5 * dot(d.xz, sun.xz) * rsqrt(len) : 0.5;
    x.y = sqrt(saturate(ground ? (horizon - d.y) / (1.0 + horizon) : (d.y - horizon) / (1.0 - horizon)));
    float2 size = float2(PURR_SKY_TABLE_WIDTH, PURR_SKY_TABLE_HEIGHT);
    return (saturate(x) * (size - 1.0) + 0.5) / size;
}

// the direction of a texel, in the frame where the sun is at azimuth 0 (+x)
float3 PurrSkyTableDirection(uint2 id, float horizon, bool ground)
{
    float2 x = id / (float2(PURR_SKY_TABLE_WIDTH, PURR_SKY_TABLE_HEIGHT) - 1.0);
    float mu = ground ? horizon - x.y * x.y * (1.0 + horizon) : horizon + x.y * x.y * (1.0 - horizon);
    mu = clamp(mu, -1.0, 1.0);
    float cosPhi = x.x * 2.0 - 1.0;
    float sinPhi = sqrt(saturate(1.0 - cosPhi * cosPhi));
    float s = sqrt(saturate(1.0 - mu * mu));
    return float3(s * cosPhi, mu, s * sinPhi);
}

#endif
