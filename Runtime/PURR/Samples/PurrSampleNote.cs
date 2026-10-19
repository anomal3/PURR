namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR samples: what a sample scene shows and where its settings live - shown in the inspector and in Window > PURR >
    /// Feature Guide (the feature it belongs to: <see cref="feature"/>, the guide's id).
    /// </summary>
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrCat.png")]
    [AddComponentMenu("Rendering/PURR Sample Note")]
    public sealed class PurrSampleNote : MonoBehaviour
    {
        [Tooltip("The PURR Feature Guide entry this sample belongs to.")]
        public string feature;

        [Tooltip("What to look at in this scene.")]
        [TextArea(4, 20)]
        public string text;
    }
}
