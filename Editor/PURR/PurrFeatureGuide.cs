using System;
using System.Linq;
using UnityEditor.PackageManager.UI;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR: Window > PURR > Feature Guide - every PURR feature with what it does, where its settings live, its cost and,
    /// where there is one, a button that imports its Package Manager sample (the package's Samples~) and opens its scene.
    /// </summary>
    public sealed class PurrFeatureGuide : EditorWindow
    {
        const string k_Package = "com.unity.render-pipelines.universal";

        sealed class Feature
        {
            public string id, category, title, what, settings, cost, sample;
        }

        static readonly Feature[] k_Features =
        {
            new Feature { id = "water", category = "Water", title = "Water Surfaces",
                what = "HDRP's water on URP: oceans, rivers and pools. High quality simulates HDRP's FFT spectrum on the GPU (two swell bands and ripples), with foam where the waves fold, caustics, refraction with absorption, screen-space planar reflections, the light scattered in the waves and HDRP's water lighting. Mobile quality: four Gerstner waves, scrolling ripples and shore foam in one pass - no compute shaders, no colour copy (Android, iOS, Quest). Scripts read the water's height (floating objects).",
                settings = "GameObject > Rendering > PURR Water Surface > Ocean / River / Pool (HDRP's presets; component PURR Water Surface: geometry Infinite / Quad / Custom Mesh, quality, wind, chaos, scattering, absorption, foam, caustics).\nRender features: PURR Water, Water Quality (Auto: Mobile on mobile platforms, High elsewhere).\nScripts: PurrWaterSurface.GetHeight(position), IsUnderwater(position).",
                cost = "1080p, RTX 3060: High ~1.4 ms (surface 0.6, reflections 0.3, simulation and caustics 0.12); Mobile ~0.2-0.3 ms.",
                sample = "PURR Water" },
            new Feature { id = "underwater", category = "Water", title = "Underwater",
                what = "The view from inside a water surface's water body, per pixel: HDRP's absorption and in-scattering along the view, the surface from below (Snell's window, total internal reflection), caustics on what is under water, light shafts, a wobble; the water line cuts through the picture when the camera is half submerged. Scripts without a water surface: a flat sea at PurrUnderwater.scriptWaterLevel.",
                settings = "Water surface: Underwater, Volume Depth, Absorption Distance Multiplier.\nVolume: PURR/Underwater (intensity, visibility, exposure, distortion, light shafts, caustics, vignette).\nRender feature: PURR Underwater.",
                cost = "~0.1-0.15 ms at 1080p while the camera is at or under the water; nothing above it.",
                sample = "PURR Water" },
            new Feature { id = "drops", category = "Water", title = "Water Drops on the Lens",
                what = "Drops that refract the picture and run down the lens: by themselves when the camera comes out of the water (they dry up), or kept by a volume or a script (rain, spray, a waterfall).",
                settings = "Volume: PURR/Water Drops (intensity, size, speed, dry time).\nScripts: PurrWaterDrops.scriptIntensity, PurrWaterDrops.Splash(camera).\nRender feature: PURR Water Drops.",
                cost = "~0.05 ms at 1080p while there are drops.", sample = "PURR Water" },
            new Feature { id = "water-decals", category = "Water", title = "Water Deformation and Decals",
                what = "HDRP's water decals: PURR Water Decal components raise or lower the water (bow waves, wakes, ripples from impacts) and leave foam that builds up and fades, in a region around the main camera. Their materials render once into a decal atlas; moving, scaling and fading decals is free. High and Mobile quality; with High quality, GetHeight() includes the deformation.",
                settings = "Water surface: Deformation, Deformation Res, Decal Region Size / Anchor, Foam, Foam Resolution, Foam Persistence Multiplier.\nGameObject > Rendering > PURR Water Decal (component: material, region size, amplitude, foam dimmers, resolution, update mode).\nMaterial: PURR/Water Decal (a map: R height, G surface foam, B deep foam; or a circle).\nRender feature: PURR Water Decals.",
                cost = "Only while decals overlap a region: one quad per decal into the region textures, two small full-screen passes over the region (not measured yet).",
                sample = "PURR Water" },
            new Feature { id = "distortion", category = "Materials", title = "Distortion",
                what = "HDRP's distortion: transparent surfaces shift what is behind them on screen by a vector map and blur it - heat haze, shock waves, rough glass. PURR/Unlit (HDRP Unlit's material: an HDRP/Unlit material switches over as it is, Distortion Only included) and PURR/Lit draw their DistortionVectors pass after the transparent objects; the camera's colour is then shifted, blurred from its mips where the map's blue channel asks for it.",
                settings = "PURR/Unlit or PURR/Lit material, Surface Type Transparent: Distortion (blend mode Add / Multiply / Replace, Distortion Only, Depth Test, Vector Map with scale and bias, Intensity in pixels, Blur Intensity and remapping; PURR: Vertex Color Alpha weighs it for particles).\nScripts: HDRP's property names (_DistortionEnable, _DistortionOnly, _DistortionScale ...), then PurrUnlitShaderGUI.SetupMaterial(material) (editor) as HDRP's HDMaterial.ValidateMaterial.\nTools > PURR > Convert Materials to PURR Lit: HDRP/Unlit to PURR/Unlit.\nRender feature: PURR Distortion.",
                cost = "~0.15 ms at 1080p every frame while the render feature is on (colour copy with mips, full-screen pass), plus the distortion surfaces' own draws." },
            new Feature { id = "ray-tracing", category = "Lighting", title = "Ray Tracing",
                what = "PURR's inline ray tracing scene (DXR 1.1) behind PURR GI, PURR Reflections' off-screen part, Ray-Traced Shadows and Ray-Traced Ambient Occlusion. Project Settings > Graphics > URP > PURR shows whether this editor can trace rays (Direct3D 12 or Vulkan and an RTX / RX 6000+ / Arc GPU) and switches Windows to Direct3D 12.",
                settings = "Render feature: PURR Ray Tracing (with the status and the Direct3D 12 button).\nVolumes: PURR/Global Illumination, PURR/Reflections, PURR/Ray-Traced Shadows, PURR/Ray-Traced Ambient Occlusion.",
                cost = "The acceleration structure's build when the scene changes; each effect its own (see them).", sample = "PURR Ray Tracing" },
            new Feature { id = "path-tracing", category = "Lighting", title = "Path Tracing",
                what = "HDRP's path tracer on URP: one path per pixel and frame through PURR's ray tracing scene - the sun and the lamps by shadow rays at every hit, the sky where rays escape, bounces over diffuse materials. The samples average over frames (the image converges while the camera and the lights stand still, and restarts when they move). Recording with accumulation (PurrRecording: sub-frames, motion blur by a virtual shutter) averages rasterized frames the same way. Replaces the rasterized frame; no denoiser yet.",
                settings = "Volume: PURR/Path Tracing (enable, maximum samples, minimum and maximum depth, maximum intensity, sky importance sampling). Render feature: PURR Path Tracing. Needs DX12 and a GPU with ray tracing.",
                cost = "Scales with samples and depth: one path per pixel per frame; the average holds once the sample count is reached." },
            new Feature { id = "sss", category = "Materials", title = "Subsurface Scattering",
                what = "HDRP's screen-space subsurface scattering: the diffuse light of skin, wax, marble and leaves is blurred under the surface with the Normalized Burley profile of a diffusion profile. Transmission lets light from behind through thin parts (ears, fingers, leaves): thin objects keep the light's shadow, thick ones none. Material Type Translucent: transmission without the blur.",
                settings = "PURR/Lit material: Material Type Subsurface Scattering or Translucent, Diffusion Profile, Subsurface Mask, Transmission, Thickness (map).\nAsset: Create > Rendering > PURR Diffusion Profile (scattering distance in mm, texturing mode, transmission tint / mode, thickness remap).\nVolume: PURR/Subsurface Scattering (enable, the diffusion profiles in use - up to 15, sample budget).\nRender feature: PURR Subsurface Scattering.",
                cost = "~0.45 ms at 1080p for a close-up (irradiance pass 0.14, blur 0.29, composite 0.03); transmission costs a little per light on its materials only.",
                sample = "PURR Subsurface Scattering" },
            new Feature { id = "fabric-hair", category = "Materials", title = "Fabric and Hair",
                what = "HDRP's fabric and hair shading for PURR/Lit. Fabric Cotton/Wool: Charlie sheen (fuzz at grazing angles) and a soft diffuse. Fabric Silk: anisotropic GGX highlights stretched along the threads. Hair (Kajiya-Kay): two shifted, tinted highlight lobes and rim transmission. Hair (Marschner): the physical R / TT / TRT paths with absorption from the hair colour, the glow of light through the hair and multiple scattering.",
                settings = "PURR/Lit material: Material Type Fabric Cotton/Wool, Fabric Silk, Hair (Kajiya-Kay) or Hair (Marschner) and their inputs (Specular / Sheen Color, Anisotropy, shifts, secondary lobe, Cuticle Angle, Radial Smoothness, Multiple Scattering). The hair strand runs along the mesh's UV v (hair cards). Forward / Forward+ (deferred shades them as Standard).",
                cost = "A few more ALU per light on those materials; nothing elsewhere.",
                sample = "PURR Fabric and Hair" },
            new Feature { id = "planar", category = "Reflections", title = "Planar Reflection Probes",
                what = "HDRP's planar reflection probe: a mirrored camera renders the scene reflected in a plane before each camera that sees the probe's influence box; floors, water and mirrors inside the box take that reflection (rough surfaces from its blurred mips) instead of the reflection probes.",
                settings = "Component: Rendering > PURR Planar Reflection Probe (the plane is the transform's position and up axis; influence size, blend distance, resolution scale, layers, rough reflections).\nRender feature: PURR Planar Reflections.",
                cost = "A second render of the scene at the capture's resolution (+1.1 ms in the sample at half resolution, 1080p).",
                sample = "PURR Planar Reflections" },
            new Feature { id = "reflections", category = "Reflections", title = "PURR Reflections (ray traced)",
                what = "Reflections of smooth surfaces traced through the depth buffer and PURR's ray tracing scene (also what is off screen); transparent receivers (glass) too.",
                settings = "Volume: PURR/Reflections. Render feature: PURR Reflections. Needs DX12 and a GPU with ray tracing.",
                cost = "~1-1.6 ms at 1080p in large scenes.", sample = "PURR Ray Tracing" },
            new Feature { id = "gi", category = "Lighting", title = "PURR Global Illumination",
                what = "Dynamic diffuse GI from probe cascades around the camera, updated with ray tracing every frame (bounce light, sky occlusion), rough reflections from the probes, optional screen probes.",
                settings = "Volume: PURR/Global Illumination. Render feature: GI Half Resolution. Needs DX12 ray tracing.",
                cost = "~2-3 ms at 1080p (probe update + lookup).", sample = "PURR Ray Tracing" },
            new Feature { id = "rt-shadows", category = "Shadows", title = "Ray-Traced Shadows",
                what = "The sun's shadow traced per pixel (penumbra from the sun's angular diameter, contact-hardening), replacing or combined with the shadow maps.",
                settings = "Volume: PURR/Ray-Traced Shadows (mode, rays, full resolution). Needs DX12 ray tracing.",
                cost = "~1-4 ms at 1080p depending on the scene (half resolution by default).", sample = "PURR Ray Tracing" },
            new Feature { id = "rtao", category = "Shadows", title = "Ray-Traced Ambient Occlusion",
                what = "Ambient occlusion from rays through the ray tracing scene - also what the screen does not show.",
                settings = "Volume: PURR/Ray-Traced Ambient Occlusion. Needs DX12 ray tracing.",
                cost = "~1-6 ms at 1080p depending on the scene.", sample = "PURR Ray Tracing" },
            new Feature { id = "contact", category = "Shadows", title = "Contact Shadows",
                what = "HDRP's contact shadows: a short ray towards the light marched through the depth buffer finds the small occluders shadow maps miss (feet, chair legs, gaps). The sun and up to 24 point / spot lights.",
                settings = "Light: Contact Shadows (PURR) toggle (the sun, point and spot lights).\nVolume: PURR/Contact Shadows (length, opacity, distances, thickness, samples).",
                cost = "~0.16 ms per point / spot light at 1080p; the sun's inside PURR Sun Shadows.", sample = "PURR Contact Shadows" },
            new Feature { id = "sun-shadows", category = "Shadows", title = "PURR Sun Shadows",
                what = "The main light's shadow resolved per pixel before the lighting: VGeo's cached shadow clipmap where it has pages, URP's cascades elsewhere, soft penumbrae from the sun's angular diameter, the clouds' and contact shadows.",
                settings = "Render features: PURR Sun Shadows, Sun Shadow Detail, Sun Shadow Level Blend, Sun Angular Diameter.", cost = "~0.3-0.9 ms at 1080p." },
            new Feature { id = "hbao", category = "Shadows", title = "PURR HBAO",
                what = "Horizon-based ambient occlusion in the slot of URP's SSAO.", settings = "Volume: PURR/HBAO. Render features: PURR HBAO, HBAO Quality.", cost = "~0.4-0.7 ms at 1080p." },
            new Feature { id = "fog", category = "Atmosphere", title = "Fog and Volumetric Fog",
                what = "HDRP's height fog lit by the sky, and volumetric fog: light shafts from the sun and lamps (with their shadows), VGeo's clipmap and the clouds' shadow, local fog boxes (Local Volumetric Fog, optional 3D density masks), a geometry-aware filter.",
                settings = "Volume: PURR/Fog (Volumetric Fog and its parameters).\nComponent: Rendering > PURR Local Volumetric Fog.\nRender feature: PURR Fog.",
                cost = "~0.25-0.55 ms at 1080p.", sample = "PURR Volumetric Fog" },
            new Feature { id = "clouds", category = "Atmosphere", title = "Volumetric Clouds",
                what = "HDRP's volumetric cloud layer: presets or custom, wind, cloud shadows on the ground, clouds in the sky reflection.",
                settings = "Volume: PURR/Volumetric Clouds (preset, wind, shadows, resolution). Render feature: PURR Volumetric Clouds.",
                cost = "~0.5 ms at 1080p (half resolution), 0.25 ms quarter.", sample = "PURR Volumetric Clouds" },
            new Feature { id = "sky", category = "Atmosphere", title = "PURR Sky",
                what = "The skybox rendered into PURR's own GGX-convolved reflection cubemap whenever it changes (sky of the reflections and GI).",
                settings = "Render features: PURR Sky, Sky Reflection Size. Shaders PURR/Skybox and PURR/Skybox Physical.", cost = "Only when the sky changes." },
            new Feature { id = "taa", category = "Camera", title = "PURR TAA and Depth of Field",
                what = "HDRP's temporal antialiasing (anti-flicker, sharpening) for cameras using TAA; HDRP's order TAA before depth of field with the depth of field's stabilization against contour shimmer.",
                settings = "Volume: PURR/Temporal Anti-aliasing, Depth of Field (mode PURR Cinematic; Focus Mode Physical Camera or HDRP's Manual Ranges). Render features: PURR TAA, TAA Before Depth of Field.",
                cost = "TAA ~0.3 ms, DoF stabilization ~0.17 ms at 1080p." },
            new Feature { id = "exposure", category = "Camera", title = "Exposure and Anti-Flicker",
                what = "Physical light units with automatic exposure (PURR/Exposure); specular antialiasing and a firefly filter (PURR/Anti-Flicker).",
                settings = "Volumes: PURR/Exposure, PURR/Anti-Flicker. Render feature: PURR Anti-Flicker.", cost = "Negligible." },
            new Feature { id = "lighting-details", category = "Lighting", title = "Lighting details",
                what = "Light Radius Specular (lamps' highlights as spheres), Specular Horizon Occlusion, Back Face Shadowing, Multi-Bounce AO, HDRP Lit BRDF (HDRP's specular instead of URP's approximations), Sky Reflection Occlusion, Micro Shadowing (the occlusion map also shades the sun) - fixes of URP's lighting that PURR/Lit, URP Lit and Shader Graph Lit share.",
                settings = "Render features of the same names (Project Settings > Graphics > URP > PURR). Volume: PURR/Micro Shadowing.", cost = "Negligible." },
            new Feature { id = "custom-pass", category = "Scripting", title = "Custom Passes",
                what = "HDRP's Custom Pass system: your own rendering at a point of URP's frame (before rendering, after the opaque depth and normals, after the opaque color / sky, before refraction, before transparents, before or after post-processing) for the cameras inside a volume - outlines, overlays, full-screen effects, objects drawn with another material. Built-in passes: Full Screen (a material over the screen) and Draw Renderers (layers, render queues, override material / shader, depth and stencil).",
                settings = "GameObject > Rendering > PURR Custom Pass Volume (global or local with colliders and fade radius, injection point, priority, target camera, the passes - Add Custom Pass lists every PurrCustomPass type).\nScripts: derive from PurrCustomPass (Setup / Execute(PurrCustomPassContext) / Cleanup), PurrCustomPassVolume.AddPassOfType<T>(), RegisterGlobalCustomPass, PurrCustomPassUtils (DrawRenderers, FullScreenPass, ClearCustomBuffers).",
                cost = "Only what the passes draw; nothing without volumes." },
            new Feature { id = "skinning", category = "Performance", title = "PURR Skinning",
                what = "Skinned meshes skinned in compute from a compact vertex format with sparse blend shapes.",
                settings = "Component: PURR Skinned Mesh. Render feature: PURR Skinning.", cost = "Saves CPU and memory bandwidth for many characters." },
            new Feature { id = "framegen", category = "Performance", title = "Frame Generation (FSR 3.1)",
                what = "AMD FSR 3.1 frame generation in Windows D3D12 players: twice the shown frames, NVIDIA Reflex / AMD Anti-Lag 2.",
                settings = "Render feature: Frame Generation (FSR 3.1). Project Settings > Frame Generation. Needs com.unity.ugui.", cost = "Players only; nothing in the editor." },
        };

        Vector2 m_ListScroll, m_PageScroll;
        int m_Selected;

        [MenuItem("Window/PURR/Feature Guide", priority = 10)]
        public static void Open() => Open(null);

        /// <summary>Opens the guide on a feature (its id).</summary>
        public static void Open(string featureId)
        {
            var w = GetWindow<PurrFeatureGuide>();
            w.titleContent = new GUIContent("PURR Feature Guide");
            w.minSize = new Vector2(640, 420);
            if (!string.IsNullOrEmpty(featureId))
                w.m_Selected = Mathf.Max(0, Array.FindIndex(k_Features, f => f.id == featureId));
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (var scroll = new EditorGUILayout.ScrollViewScope(m_ListScroll, GUILayout.Width(220)))
                {
                    m_ListScroll = scroll.scrollPosition;
                    string category = null;
                    for (int i = 0; i < k_Features.Length; i++)
                    {
                        var f = k_Features[i];
                        if (f.category != category)
                        {
                            category = f.category;
                            EditorGUILayout.LabelField(category, EditorStyles.boldLabel);
                        }
                        var label = f.sample != null ? f.title + "  ▶" : f.title;
                        if (GUILayout.Toggle(i == m_Selected, label, EditorStyles.toolbarButton) && i != m_Selected)
                            m_Selected = i;
                    }
                }
                using (var scroll = new EditorGUILayout.ScrollViewScope(m_PageScroll))
                {
                    m_PageScroll = scroll.scrollPosition;
                    var f = k_Features[Mathf.Clamp(m_Selected, 0, k_Features.Length - 1)];
                    var wrap = new GUIStyle(EditorStyles.label) { wordWrap = true, richText = true };
                    EditorGUILayout.LabelField(f.title, new GUIStyle(EditorStyles.largeLabel) { fontSize = 18, fontStyle = FontStyle.Bold });
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField(f.what, wrap);
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField("Settings", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(f.settings, wrap);
                    EditorGUILayout.Space();
                    EditorGUILayout.LabelField("Cost", EditorStyles.boldLabel);
                    EditorGUILayout.LabelField(f.cost, wrap);
                    EditorGUILayout.Space();
                    if (f.sample != null)
                    {
                        EditorGUILayout.LabelField("Sample", EditorStyles.boldLabel);
                        EditorGUILayout.LabelField($"\"{f.sample}\" - Package Manager > PURR > Samples, or:", wrap);
                        if (GUILayout.Button("Import and open the sample", GUILayout.Height(28)))
                            ImportAndOpen(f.sample);
                    }
                    EditorGUILayout.Space();
                    if (GUILayout.Button("Open PURR render features (Project Settings > Graphics)"))
                        SettingsService.OpenProjectSettings("Project/Graphics");
                }
            }
        }

        /// <summary>Imports a PURR sample (Package Manager) if needed and opens its first scene.</summary>
        public static void ImportAndOpen(string sampleName)
        {
            var sample = Sample.FindByPackage(k_Package, null).FirstOrDefault(s => s.displayName == sampleName);
            if (string.IsNullOrEmpty(sample.displayName))
            {
                EditorUtility.DisplayDialog("PURR Feature Guide", $"The sample \"{sampleName}\" was not found in the package.", "OK");
                return;
            }
            if (!sample.isImported && !sample.Import(Sample.ImportOptions.HideImportWindow | Sample.ImportOptions.OverridePreviousImports))
                return;
            AssetDatabase.Refresh();
            string path = sample.importPath.Replace('\\', '/');
            int assets = path.IndexOf("/Assets/", StringComparison.Ordinal);
            string relative = assets >= 0 ? path.Substring(assets + 1) : path;
            var scene = AssetDatabase.FindAssets("t:Scene", new[] { relative }).Select(AssetDatabase.GUIDToAssetPath).FirstOrDefault();
            if (scene != null && EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                EditorSceneManager.OpenScene(scene);
        }
    }

    /// <summary>PURR samples' notes: the text as a help box and a link to the Feature Guide.</summary>
    [CustomEditor(typeof(PurrSampleNote))]
    sealed class PurrSampleNoteEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            var note = (PurrSampleNote)target;
            EditorGUILayout.HelpBox(note.text, MessageType.Info);
            if (GUILayout.Button("Open in the PURR Feature Guide"))
                PurrFeatureGuide.Open(note.feature);
            EditorGUILayout.Space();
            DrawDefaultInspector();
        }
    }
}
