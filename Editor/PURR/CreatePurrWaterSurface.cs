using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>PURR Water: GameObject > Rendering > PURR Water Surface - HDRP's presets (ocean, river, pool).</summary>
    internal static class CreatePurrWaterSurface
    {
        static void Create(MenuCommand menuCommand, string name, PurrWaterSurfaceType type)
        {
            var go = CoreEditorUtils.CreateGameObject(name, menuCommand.context);
            var surface = go.AddComponent<PurrWaterSurface>();
            surface.ApplyPreset(type);
        }

        [MenuItem("GameObject/Rendering/PURR Water Surface/Ocean, Sea or Lake", priority = CoreUtils.Priorities.gameObjectMenuPriority + 2)]
        static void CreateOcean(MenuCommand menuCommand) => Create(menuCommand, "Ocean", PurrWaterSurfaceType.Ocean);

        [MenuItem("GameObject/Rendering/PURR Water Surface/River", priority = CoreUtils.Priorities.gameObjectMenuPriority + 3)]
        static void CreateRiver(MenuCommand menuCommand) => Create(menuCommand, "River", PurrWaterSurfaceType.River);

        [MenuItem("GameObject/Rendering/PURR Water Surface/Pool", priority = CoreUtils.Priorities.gameObjectMenuPriority + 4)]
        static void CreatePool(MenuCommand menuCommand) => Create(menuCommand, "Pool", PurrWaterSurfaceType.Pool);

        // PURR: water decals (HDRP's GameObject > Water > Decal)
        [MenuItem("GameObject/Rendering/PURR Water Decal", priority = CoreUtils.Priorities.gameObjectMenuPriority + 5)]
        static void CreateDecal(MenuCommand menuCommand)
        {
            var go = CoreEditorUtils.CreateGameObject("Water Decal", menuCommand.context);
            go.AddComponent<PurrWaterDecal>();
            foreach (var surface in PurrWaterSurface.surfaces)
            {
                if (surface.deformation)
                    continue;
                Undo.RecordObject(surface, "Water Decal");
                surface.deformation = true;
                EditorUtility.SetDirty(surface);
            }
        }

        [MenuItem("CONTEXT/PurrWaterSurface/Preset: Ocean, Sea or Lake")]
        static void PresetOcean(MenuCommand command) => Preset(command, PurrWaterSurfaceType.Ocean);

        [MenuItem("CONTEXT/PurrWaterSurface/Preset: River")]
        static void PresetRiver(MenuCommand command) => Preset(command, PurrWaterSurfaceType.River);

        [MenuItem("CONTEXT/PurrWaterSurface/Preset: Pool")]
        static void PresetPool(MenuCommand command) => Preset(command, PurrWaterSurfaceType.Pool);

        static void Preset(MenuCommand command, PurrWaterSurfaceType type)
        {
            var surface = (PurrWaterSurface)command.context;
            Undo.RecordObject(surface, "Water Surface Preset");
            surface.ApplyPreset(type);
            EditorUtility.SetDirty(surface);
        }
    }
}
