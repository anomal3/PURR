using System;
using System.Collections.Generic;
using UnityEngine.Serialization;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Custom Pass Volume: HDRP's CustomPassVolume on URP - runs its <see cref="customPasses"/> at its
    /// <see cref="injectionPoint"/> for the cameras inside it (global: every camera; local: inside its colliders, fading over
    /// <see cref="fadeRadius"/>). Base cameras only (an overlay camera of a stack: set it as <see cref="targetCamera"/>);
    /// the camera's Volume Mask filters the volume's layer as HDRP's.
    /// </summary>
    [ExecuteAlways]
    [Icon("Packages/com.unity.render-pipelines.universal/Editor/PURR/Icons/PurrCat.png")]
    [AddComponentMenu("Rendering/PURR Custom Pass Volume")]
    public class PurrCustomPassVolume : MonoBehaviour
    {
        [SerializeField, FormerlySerializedAs("isGlobal")]
        bool m_IsGlobal = true;

        /// <summary>Whether the volume affects every camera (true) or the cameras inside its colliders (false).</summary>
        public bool isGlobal
        {
            get => m_IsGlobal;
            set => m_IsGlobal = value;
        }

        /// <summary>Distance from the colliders where the passes start to run; <see cref="fadeValue"/> fades over it (local volumes).</summary>
        [Min(0)]
        public float fadeRadius;

        /// <summary>Order of the volumes at the same injection point: a higher priority runs first.</summary>
        public float priority;

        /// <summary>The passes, in their order.</summary>
        [SerializeReference]
        public List<PurrCustomPass> customPasses = new List<PurrCustomPass>();

        /// <summary>Where in the frame the passes run.</summary>
        public PurrCustomPassInjectionPoint injectionPoint = PurrCustomPassInjectionPoint.BeforeTransparent;

        [SerializeField]
        internal Camera m_TargetCamera;

        [SerializeField]
        internal bool useTargetCamera;

        /// <summary>Runs the volume for this camera only (any render type), ignoring global / local and the Volume Mask; null: off.</summary>
        public Camera targetCamera
        {
            get => useTargetCamera ? m_TargetCamera : null;
            set
            {
                m_TargetCamera = value;
                useTargetCamera = value != null;
            }
        }

        /// <summary>0..1: 1 inside the colliders (or global), 0 at <see cref="fadeRadius"/> from them.</summary>
        public float fadeValue { get; private set; }

        internal readonly List<Collider> m_Colliders = new List<Collider>();

        /// <summary>The colliders of a local volume (this GameObject's).</summary>
        public List<Collider> colliders => m_Colliders;

        readonly List<Collider> m_OverlappingColliders = new List<Collider>();

        static readonly HashSet<PurrCustomPassVolume> s_ActiveVolumes = new HashSet<PurrCustomPassVolume>();
        static readonly List<PurrCustomPassVolume> s_OverlappingVolumes = new List<PurrCustomPassVolume>();
        static readonly Dictionary<PurrCustomPassInjectionPoint, List<GlobalCustomPass>> s_GlobalCustomPasses = new Dictionary<PurrCustomPassInjectionPoint, List<GlobalCustomPass>>();
        static readonly List<GlobalCustomPass> s_EmptyGlobalList = new List<GlobalCustomPass>();

#if UNITY_EDITOR
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterAssembliesLoaded)]
        static void ResetStaticsOnLoad()
        {
            s_ActiveVolumes.Clear();
            s_OverlappingVolumes.Clear();
            s_GlobalCustomPasses.Clear();
        }
#endif

        /// <summary>A pass registered for every camera at an injection point (<see cref="RegisterGlobalCustomPass"/>).</summary>
        public readonly struct GlobalCustomPass
        {
            /// <summary>Order: a higher priority runs first.</summary>
            public readonly float priority;
            /// <summary>The pass.</summary>
            public readonly PurrCustomPass instance;

            /// <summary>Deconstructs into (instance, priority).</summary>
            public void Deconstruct(out PurrCustomPass instance, out float priority)
            {
                instance = this.instance;
                priority = this.priority;
            }

            internal GlobalCustomPass(float priority, PurrCustomPass instance)
            {
                this.priority = priority;
                this.instance = instance;
            }
        }

        /// <summary>Runs a pass for every camera at an injection point, before the volumes' passes (higher priority first).</summary>
        public static void RegisterGlobalCustomPass(PurrCustomPassInjectionPoint injectionPoint, PurrCustomPass customPassInstance, float priority = 0)
        {
            if (customPassInstance == null)
                return;
            if (!s_GlobalCustomPasses.TryGetValue(injectionPoint, out var list))
                s_GlobalCustomPasses[injectionPoint] = list = new List<GlobalCustomPass>();
            int index = list.FindIndex(p => p.priority < priority);
            list.Insert(index < 0 ? list.Count : index, new GlobalCustomPass(priority, customPassInstance));
            PurrCustomPassSystem.EnsureHooks();
        }

        /// <summary>As <see cref="RegisterGlobalCustomPass"/>, unless a pass of the same type is already registered there; true: registered.</summary>
        public static bool RegisterUniqueGlobalCustomPass(PurrCustomPassInjectionPoint injectionPoint, PurrCustomPass customPassInstance, float priority = 0)
        {
            if (customPassInstance == null)
                return false;
            if (s_GlobalCustomPasses.TryGetValue(injectionPoint, out var list))
                foreach (var pass in list)
                    if (pass.instance != null && pass.instance.GetType() == customPassInstance.GetType())
                        return false;
            RegisterGlobalCustomPass(injectionPoint, customPassInstance, priority);
            return true;
        }

        /// <summary>Removes a global pass from every injection point (its Cleanup runs); true: removed.</summary>
        public static bool UnregisterGlobalCustomPass(PurrCustomPass customPassInstance)
        {
            bool removed = false;
            foreach (var list in s_GlobalCustomPasses.Values)
                removed |= list.RemoveAll(p => p.instance == customPassInstance) > 0;
            if (removed)
                customPassInstance?.CleanupPassInternal();
            return removed;
        }

        /// <summary>Removes a global pass from an injection point; true: removed.</summary>
        public static bool UnregisterGlobalCustomPass(PurrCustomPassInjectionPoint injectionPoint, PurrCustomPass customPassInstance)
        {
            return s_GlobalCustomPasses.TryGetValue(injectionPoint, out var list) && list.RemoveAll(p => p.instance == customPassInstance) > 0;
        }

        /// <summary>Removes every global pass (their Cleanup runs); true: any removed.</summary>
        public static bool UnregisterAllGlobalCustomPasses()
        {
            bool removed = false;
            foreach (var list in s_GlobalCustomPasses.Values)
            {
                foreach (var pass in list)
                    pass.instance?.CleanupPassInternal();
                removed |= list.Count > 0;
                list.Clear();
            }
            return removed;
        }

        /// <summary>The global passes of an injection point (enabled or not).</summary>
        public static List<GlobalCustomPass> GetGlobalCustomPasses(PurrCustomPassInjectionPoint injectionPoint)
        {
            return s_GlobalCustomPasses.TryGetValue(injectionPoint, out var list) ? list : s_EmptyGlobalList;
        }

        /// <summary>The volumes running at an injection point for the camera being rendered (in their order).</summary>
        public static void GetActivePassVolumes(PurrCustomPassInjectionPoint injectionPoint, List<PurrCustomPassVolume> volumes)
        {
            volumes.Clear();
            foreach (var volume in s_OverlappingVolumes)
                if (volume.injectionPoint == injectionPoint)
                    volumes.Add(volume);
        }

        /// <summary>Adds a new pass of a type to <see cref="customPasses"/>.</summary>
        public T AddPassOfType<T>() where T : PurrCustomPass => AddPassOfType(typeof(T)) as T;

        /// <summary>Adds a new pass of a type to <see cref="customPasses"/>; null if it is not a PurrCustomPass.</summary>
        public PurrCustomPass AddPassOfType(Type passType)
        {
            if (passType == null || !typeof(PurrCustomPass).IsAssignableFrom(passType) || passType.IsAbstract)
            {
                Debug.LogError($"Can't add pass type {passType} to the list because it does not inherit from PurrCustomPass.");
                return null;
            }
            var customPass = Activator.CreateInstance(passType) as PurrCustomPass;
            customPasses.Add(customPass);
            return customPass;
        }

        void OnEnable()
        {
            customPasses.RemoveAll(c => c == null);
            GetComponents(m_Colliders);
            s_ActiveVolumes.Add(this);
            PurrCustomPassSystem.EnsureHooks();
        }

        void OnDisable()
        {
            s_ActiveVolumes.Remove(this);
            s_OverlappingVolumes.Remove(this);
            CleanupPasses();
        }

#if UNITY_EDITOR
        // the editor refreshes the colliders every frame (added / removed while editing)
        void Update() => GetComponents(m_Colliders);
#endif

        internal void CleanupPasses()
        {
            foreach (var pass in customPasses)
                pass?.CleanupPassInternal();
        }

        static bool HasActive => s_ActiveVolumes.Count > 0;

        internal static bool AnyFor(PurrCustomPassInjectionPoint injectionPoint, Camera camera)
        {
            foreach (var (pass, _) in GetGlobalCustomPasses(injectionPoint))
                if (pass != null && pass.WillBeExecuted(camera))
                    return true;
            foreach (var volume in s_OverlappingVolumes)
                if (volume.injectionPoint == injectionPoint)
                    foreach (var pass in volume.customPasses)
                        if (pass != null && pass.WillBeExecuted(camera))
                            return true;
            return false;
        }

        bool IsVisible(Camera camera, bool baseCamera)
        {
            if (useTargetCamera)
                return m_TargetCamera == camera;
            if (!baseCamera)
                return false;
#if UNITY_EDITOR
            if (camera.cameraType == CameraType.SceneView && UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject))
                return false;
#endif
            // the camera's Volume Mask (HDRP: hdCamera.volumeLayerMask; the Scene view shows every volume)
            if (camera.cameraType != CameraType.SceneView)
            {
                int mask = camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) ? (int)data.volumeLayerMask : 1;
                if ((mask & (1 << gameObject.layer)) == 0)
                    return false;
            }
            return true;
        }

        /// <summary>The volumes affecting the camera, their fade, their order (HDRP's CustomPassVolume.Update).</summary>
        internal static void Update(Camera camera, bool baseCamera)
        {
            s_OverlappingVolumes.Clear();
            if (!HasActive)
                return;
            Transform anchor = camera.transform;
            if (camera.TryGetComponent<UniversalAdditionalCameraData>(out var data) && data.volumeTrigger != null)
                anchor = data.volumeTrigger;
            Vector3 triggerPos = anchor.position;

            foreach (var volume in s_ActiveVolumes)
            {
                if (volume == null || !volume.IsVisible(camera, baseCamera))
                    continue;
                if (volume.useTargetCamera || volume.isGlobal)
                {
                    volume.fadeValue = 1f;
                    s_OverlappingVolumes.Add(volume);
                    continue;
                }
                if (volume.m_Colliders.Count == 0)
                    continue;

                volume.m_OverlappingColliders.Clear();
                float sqrFadeRadius = Mathf.Max(float.Epsilon, volume.fadeRadius * volume.fadeRadius);
                float minSqrDistance = 1e20f;
                foreach (var collider in volume.m_Colliders)
                {
                    if (!collider || !collider.enabled)
                        continue;
                    if (collider is MeshCollider m && !m.convex) // ClosestPoint needs convex colliders
                        continue;
                    var d = (collider.ClosestPoint(triggerPos) - triggerPos).sqrMagnitude;
                    minSqrDistance = Mathf.Min(minSqrDistance, d);
                    if (d <= sqrFadeRadius)
                        volume.m_OverlappingColliders.Add(collider);
                }
                volume.fadeValue = 1f - Mathf.Clamp01(Mathf.Sqrt(minSqrDistance / sqrFadeRadius));
                if (volume.m_OverlappingColliders.Count > 0)
                    s_OverlappingVolumes.Add(volume);
            }

            // higher priority first; same priority: smaller local volumes first, the global ones last
            s_OverlappingVolumes.Sort((v1, v2) =>
            {
                static float Extent(PurrCustomPassVolume volume)
                {
                    float extent = 0f;
                    foreach (var collider in volume.m_OverlappingColliders)
                        extent += collider.bounds.extents.magnitude;
                    return extent;
                }
                if (v1.priority != v2.priority)
                    return v2.priority.CompareTo(v1.priority);
                bool g1 = v1.isGlobal || v1.useTargetCamera, g2 = v2.isGlobal || v2.useTargetCamera;
                if (g1 && g2) return 0;
                if (g1) return 1;
                if (g2) return -1;
                return Extent(v1).CompareTo(Extent(v2));
            });
        }

        /// <summary>Cleans up every pass (URP disposed).</summary>
        internal static void CleanupAll()
        {
            foreach (var volume in s_ActiveVolumes)
                if (volume != null)
                    volume.CleanupPasses();
            foreach (var list in s_GlobalCustomPasses.Values)
                foreach (var pass in list)
                    pass.instance?.CleanupPassInternal();
        }
    }
}
