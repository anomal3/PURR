#ifndef PHRR_EXPOSURE_INCLUDED
#define PHRR_EXPOSURE_INCLUDED

// PHRR's exposure (PhrrExposureSystem.cs): lights, ambient, reflections, the sky and emission are pre-exposed like in
// HDRP - physical units (lux, candela, nits) times the camera's exposure multiplier. x: the multiplier, y: its inverse,
// z: 1 while a camera with PHRR exposure renders, w: its EV100. Not set (0) or no PHRR exposure: 1 (URP as it is).
float4 _PhrrExposureParams;

float PhrrExposure()
{
    return _PhrrExposureParams.x > 0.0 ? _PhrrExposureParams.x : 1.0;
}

#endif
