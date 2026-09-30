namespace VGeo
{
    // PURR: icons of VGeo's assets and components (VGeo/Editor/Icons) in the render pipeline package that carries VGeo -
    // the HDRP fork (PHRR) or the URP fork (PURR); a path into the other package left the default asset icons
    static class VgIcons
    {
#if VGEO_HDRP
        const string k_Root = "Packages/com.unity.render-pipelines.high-definition/VGeo/Editor/Icons/";
#else
        const string k_Root = "Packages/com.unity.render-pipelines.universal/VGeo/Editor/Icons/";
#endif
        public const string Mesh = k_Root + "VgMesh.png";
        public const string Fracture = k_Root + "VgFracture.png";
        public const string Settings = k_Root + "VgSettings.png";
        public const string Terrain = k_Root + "VgTerrain.png";
    }
}
