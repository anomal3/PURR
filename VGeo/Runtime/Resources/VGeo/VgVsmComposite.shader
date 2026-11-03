// M13 virtual shadow maps: copies the cached pages of a shadow split into HDRP's shadow atlas. One
// BRG procedural draw per cached split inside HDRP's own shadow pass (atlas viewport, matrices and
// state are HDRP's): a quad per needed page (VgVsm.compute Mark list, 6 vertices each), the pixel
// shader turns the page's stored depth into this frame's device depth (SV_Depth; pancaking of
// directional lights by clamping). Pixels without a caster are discarded: the atlas keeps its clear
// value and the casters HDRP draws itself (skinned meshes, MeshRenderers, VG materials that are not
// plain depth) depth-test against the composited depth as usual.
Shader "Hidden/VGeo/VsmComposite"
{
}
