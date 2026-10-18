using System.Linq;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.UIElements;

namespace UnityEditor.Rendering.Universal
{
    /// <summary>
    /// PURR: Project Settings > Graphics > URP, category PURR - the render features as they are, with the ray tracing status
    /// under PURR Ray Tracing (the editor's graphics API, the GPU) and a button that moves Direct3D 12 to the top of the
    /// Windows graphics APIs: on Direct3D 11 PURR's ray-traced effects were simply missing and nothing said why.
    /// </summary>
    [CustomPropertyDrawer(typeof(PurrRenderFeatures))]
    class PurrRenderFeaturesDrawer : PropertyDrawer
    {
        public override VisualElement CreatePropertyGUI(SerializedProperty property)
        {
            var root = new VisualElement();
            var it = property.Copy();
            var end = it.GetEndProperty();
            bool enterChildren = true;
            while (it.NextVisible(enterChildren) && !SerializedProperty.EqualContents(it, end))
            {
                enterChildren = false;
                root.Add(new PropertyField(it.Copy()));
                if (it.name == "m_RayTracing")
                    root.Add(RayTracingStatus());
            }
            return root;
        }

        static VisualElement RayTracingStatus()
        {
            var box = new VisualElement();
            box.style.marginLeft = 15;
            var device = SystemInfo.graphicsDeviceType;
            bool api = device == GraphicsDeviceType.Direct3D12 || device == GraphicsDeviceType.Vulkan;
            if (PurrRtScene.HardwareSupported)
            {
                box.Add(new HelpBox($"Ray tracing available: {device}, {SystemInfo.graphicsDeviceName}. Enable the effects per scene with the volume components PURR/Global Illumination, PURR/Reflections, PURR/Ray-Traced Shadows and PURR/Ray-Traced Ambient Occlusion (Window > PURR > Feature Guide).", HelpBoxMessageType.Info));
                return box;
            }
            if (!api)
            {
                bool d3d12First = PlayerSettings.GetGraphicsAPIs(BuildTarget.StandaloneWindows64).FirstOrDefault() == GraphicsDeviceType.Direct3D12 &&
                                  !PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64);
                string text = d3d12First
                    ? $"The editor still runs on {device}: Direct3D 12 is first in the Windows graphics APIs - restart the editor to use it (ray tracing needs Direct3D 12 or Vulkan)."
                    : $"The editor runs on {device}: ray tracing needs Direct3D 12 (or Vulkan). Player Settings > Other Settings > Graphics APIs for Windows: Direct3D12 first, then restart the editor.";
                box.Add(new HelpBox(text, HelpBoxMessageType.Warning));
                if (Application.platform == RuntimePlatform.WindowsEditor)
                {
                    var button = new Button(SwitchToD3D12) { text = d3d12First ? "Restart the Editor" : "Use Direct3D 12 and Restart the Editor" };
                    button.style.alignSelf = Align.FlexStart;
                    box.Add(button);
                }
                return box;
            }
            box.Add(new HelpBox($"{SystemInfo.graphicsDeviceName} cannot trace rays ({device}): PURR's ray-traced effects stay off. Needs NVIDIA RTX, AMD RX 6000 or newer, Intel Arc.", HelpBoxMessageType.Warning));
            return box;
        }

        static void SwitchToD3D12()
        {
            var target = BuildTarget.StandaloneWindows64;
            var apis = PlayerSettings.GetGraphicsAPIs(target).Where(a => a != GraphicsDeviceType.Direct3D12).ToList();
            apis.Insert(0, GraphicsDeviceType.Direct3D12);
            if (!EditorUtility.DisplayDialog("PURR Ray Tracing",
                    "Direct3D 12 becomes the first graphics API for Windows (the editor and Windows players) and the editor restarts. Unsaved changes are asked about first.",
                    "Switch and Restart", "Cancel"))
                return;
            PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
            PlayerSettings.SetGraphicsAPIs(target, apis.ToArray());
            AssetDatabase.SaveAssets();
            EditorApplication.OpenProject(System.IO.Directory.GetCurrentDirectory());
        }
    }
}
