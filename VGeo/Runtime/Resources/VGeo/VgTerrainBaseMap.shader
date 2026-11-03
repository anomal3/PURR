// M8: bakes the composited albedo of a virtual geometry terrain (HDRP TerrainLit's splat blend) into
// a base map for the HDRP/Lit fallback material (views without the visibility buffer). Rendered by
// VirtualGeometryTerrain with one full-screen triangle; properties are copied from the terrain's
// resolve material (Hidden/VGeo/TerrainLitResolve).
Shader "Hidden/VGeo/TerrainBaseMap"
{
    FallBack Off
}
