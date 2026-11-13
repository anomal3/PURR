namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// PURR Grass interaction map: one square around the tracked camera (the main camera in play mode, the Scene view's in
    /// edit mode) shared by all PURR Grass. Each frame PurrGrassInteract (PurrGrassGenerate.compute) moves it with the camera
    /// texel by texel, lets the pressed grass recover and stamps the PurrGrassInteractor spheres; PurrGrass.shader bends
    /// the blades by it. Time Ghost simulates a spring per blade near the camera - this keeps only its look (pressed grass
    /// lying away from the presser and standing up again) for the cost of one small texture.
    /// </summary>
    static class PurrGrassInteraction
    {
        const int k_MaxInteractors = 256;

        static RenderTexture s_Current, s_Previous;
        static GraphicsBuffer s_Interactors;
        static readonly Vector4[] s_InteractorData = new Vector4[k_MaxInteractors * 2];
        static CommandBuffer s_Cmd;
        static ComputeShader s_Compute;
        static int s_Kernel = -1;
        static int s_LastFrame = -1;
        static Vector2Int s_OriginTexel;
        static float s_LastTime = -1f;
        static bool s_Valid;

        static readonly int k_Interaction = Shader.PropertyToID("_PurrGrassInteraction");
        static readonly int k_InteractionParamsGlobal = Shader.PropertyToID("_PurrGrassInteractionParams");
        static readonly int k_Prev = Shader.PropertyToID("_InteractionPrev");
        static readonly int k_Out = Shader.PropertyToID("_InteractionOut");
        static readonly int k_Interactors = Shader.PropertyToID("_Interactors");
        static readonly int k_Params = Shader.PropertyToID("_InteractionParams");
        static readonly int k_Origin = Shader.PropertyToID("_InteractionOrigin");
        static readonly int k_Shift = Shader.PropertyToID("_InteractionShift");

        static bool IsTracked(Camera camera)
        {
            if (Application.isPlaying)
            {
                Camera main = Camera.main;
                return main != null ? camera == main : camera.cameraType == CameraType.Game;
            }
            return camera.cameraType == CameraType.SceneView;
        }

        static PurrGrass Settings()
        {
            var instances = PurrGrass.instances;
            for (int i = 0; i < instances.Count; i++)
            {
                if (instances[i].interaction)
                    return instances[i];
            }
            return null;
        }

        internal static void Update(Camera camera)
        {
            if (s_LastFrame == Time.frameCount || !IsTracked(camera))
                return;
            PurrGrass settings = Settings();
            if (settings == null || !SystemInfo.supportsComputeShaders)
            {
                Shader.SetGlobalVector(k_InteractionParamsGlobal, Vector4.zero);
                return;
            }
            s_LastFrame = Time.frameCount;

            if (s_Compute == null)
            {
                s_Compute = Resources.Load<ComputeShader>("PurrGrass/PurrGrassGenerate");
                if (s_Compute == null)
                    return;
                s_Kernel = s_Compute.FindKernel("PurrGrassInteract");
            }

            int resolution = Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(settings.interactionResolution, 64)), 64, 2048);
            float size = Mathf.Max(settings.interactionArea, 4f);
            float texel = size / resolution;
            if (s_Current == null || s_Current.width != resolution)
            {
                Release();
                s_Current = Create(resolution);
                s_Previous = Create(resolution);
                s_Valid = false;
            }
            s_Interactors ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, k_MaxInteractors * 2, 16);
            s_Cmd ??= new CommandBuffer { name = "PURR Grass Interaction" };

            float now = Application.isPlaying ? Time.time : Time.realtimeSinceStartup;
            float deltaTime = s_LastTime < 0f ? 0f : Mathf.Clamp(now - s_LastTime, 0f, 0.25f);
            s_LastTime = now;

            // Follow the camera texel by texel (no swimming)
            Vector3 cam = camera.transform.position;
            var origin = new Vector2Int(Mathf.FloorToInt(cam.x / texel) - resolution / 2, Mathf.FloorToInt(cam.z / texel) - resolution / 2);
            Vector2Int shift = s_Valid ? origin - s_OriginTexel : new Vector2Int(resolution * 4, 0);
            s_OriginTexel = origin;
            s_Valid = true;
            Vector2 originWorld = new Vector2(origin.x * texel, origin.y * texel);

            int count = 0;
            var interactors = PurrGrassInteractor.interactors;
            float reach = size * 0.5f;
            for (int i = 0; i < interactors.Count && count < k_MaxInteractors; i++)
            {
                var interactor = interactors[i];
                interactor.UpdateMovement(deltaTime);
                Vector3 c = interactor.center;
                float r = interactor.worldRadius;
                if (r <= 0f || interactor.strength <= 0f || Mathf.Abs(c.x - cam.x) > reach + r || Mathf.Abs(c.z - cam.z) > reach + r)
                    continue;
                Vector2 move = interactor.moveDirection * interactor.followMovement;
                s_InteractorData[count * 2] = new Vector4(c.x, c.y, c.z, r);
                s_InteractorData[count * 2 + 1] = new Vector4(interactor.strength, interactor.softness, move.x, move.y);
                count++;
            }

            var cmd = s_Cmd;
            cmd.Clear();
            if (count > 0)
                cmd.SetBufferData(s_Interactors, s_InteractorData, 0, 0, count * 2);
            float recovery = deltaTime / Mathf.Max(settings.recoveryTime, 0.05f);
            cmd.SetComputeVectorParam(s_Compute, k_Params, new Vector4(resolution, texel, recovery, count));
            cmd.SetComputeVectorParam(s_Compute, k_Origin, originWorld);
            cmd.SetComputeIntParams(s_Compute, k_Shift, shift.x, shift.y, 0, 0);
            cmd.SetComputeTextureParam(s_Compute, s_Kernel, k_Prev, s_Current);
            cmd.SetComputeTextureParam(s_Compute, s_Kernel, k_Out, s_Previous);
            cmd.SetComputeBufferParam(s_Compute, s_Kernel, k_Interactors, s_Interactors);
            int groups = (resolution + 7) / 8;
            cmd.DispatchCompute(s_Compute, s_Kernel, groups, groups, 1);
            (s_Current, s_Previous) = (s_Previous, s_Current);
            cmd.SetGlobalTexture(k_Interaction, s_Current);
            cmd.SetGlobalVector(k_InteractionParamsGlobal, new Vector4(originWorld.x, originWorld.y, 1f / size, 1f));
            Graphics.ExecuteCommandBuffer(cmd);
        }

        static RenderTexture Create(int resolution)
        {
            var rt = new RenderTexture(resolution, resolution, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
            {
                name = "PURR Grass Interaction",
                enableRandomWrite = true,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave,
            };
            rt.Create();
            return rt;
        }

        internal static void Release()
        {
            if (s_Current != null)
                CoreUtils.Destroy(s_Current);
            if (s_Previous != null)
                CoreUtils.Destroy(s_Previous);
            s_Current = s_Previous = null;
            s_Interactors?.Release();
            s_Interactors = null;
            s_Cmd?.Release();
            s_Cmd = null;
            s_Valid = false;
            s_LastFrame = -1;
            Shader.SetGlobalVector(k_InteractionParamsGlobal, Vector4.zero);
        }
    }
}
