using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    internal static class CreatePurrLocalVolumetricFog
    {
        [MenuItem("GameObject/Rendering/PURR Local Volumetric Fog", priority = CoreUtils.Priorities.gameObjectMenuPriority + 1)]
        public static void Create(MenuCommand menuCommand)
        {
            var go = CoreEditorUtils.CreateGameObject("Local Volumetric Fog", menuCommand.context);
            go.AddComponent<PurrLocalVolumetricFog>();
        }
    }
}
