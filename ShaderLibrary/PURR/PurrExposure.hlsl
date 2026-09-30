#ifndef PURR_EXPOSURE_INCLUDED
#define PURR_EXPOSURE_INCLUDED

// PURR's exposure (PurrExposureSystem.cs): lights, ambient, reflections, the sky and emission are pre-exposed like in
// HDRP - physical units (lux, candela, nits) times the camera's exposure multiplier. x: the multiplier, y: its inverse,
// z: 1 while a camera with PURR exposure renders, w: its EV100. Not set (0) or no PURR exposure: 1 (URP as it is).
float4 _PurrExposureParams;

float PurrExposure()
{
    return _PurrExposureParams.x > 0.0 ? _PurrExposureParams.x : 1.0;
}

#endif
