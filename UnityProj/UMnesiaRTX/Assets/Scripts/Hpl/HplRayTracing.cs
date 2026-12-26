using System;
using System.Collections.Generic;
using RTXMnesia.Ui;
using RTXMnesia.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace RTXMnesia.Hpl
{
    /// <summary>
    /// Hardware ray tracing (DXR) of the "Ray tracing" lighting (graphics tab), its effects chosen on the RTX tab.
    /// The pipeline asset supports ray tracing and screen space shadows (ConfigureHDRP); a camera traces rays only
    /// when its frame settings allow it, which this class sets on every game camera before rendering (water mirrors
    /// never trace). Ray-traced shadows: HDRP has a fixed number of screen space shadow slots, so each frame the map
    /// lights whose shadows show most in view (HplLightAnalysis: their share of the light of the visible surfaces) get
    /// ray-traced shadows up to the chosen count; the others keep their shadow maps. "Shadows from all lights" adds the lights
    /// HPL2 drew without shadows (most candles) to that choice; the lantern in the hand has its own setting and slot.
    /// </summary>
    public static class HplRayTracing
    {
        /// <summary>RT shadow choices: off, low, medium, high, ultra — lights traced per frame and rays per pixel.</summary>
        public static readonly int[] ShadowLights = { 0, 4, 8, 12, 16 };
        static readonly int[] ShadowSamples = { 0, 1, 1, 2, 4 };
        public const int ShadowsDefault = 2;
        /// <summary>
        /// The rays per pixel of a traced light go by the size of its source, up to the level's count: HDRP dispatches
        /// the rays of every light once per sample over the whole screen, and each dispatch costs the render thread
        /// as well as the GPU (docs/RtPerformance.md: at Ultra 24 of the frame's ~27 dispatches were shadow samples).
        /// The penumbra of a candle (1.2 cm) or a torch (6 cm) is a few pixels wide and its rays go almost the same
        /// way: one is enough. Larger sources (ovens and fires 15 cm, the spread flames of a chandelier up to 0.5 m)
        /// get two, also at Ultra: the chandeliers' 4 were 8 of the 10 shadow dispatches in the hall of 00_rainy_hall,
        /// and the denoiser leaves no visible difference (docs/RtPerformance.md, "Люстры: 2 луча").
        /// </summary>
        public const float OneSampleRadius = 0.08f;
        /// <summary>Debug (the probe's "maxrays4" mode): the earlier 4 rays of large sources at Ultra.</summary>
        public static int MaxPunctualSamples = 2;
        /// <summary>Lighting probe: compare with the full sample count and filter for every selected light.</summary>
        public static bool AdaptiveShadowSamples = true;
        public static int SamplesFor(float sourceRadius, int level) =>
            Mathf.Min(ShadowSamples[level], sourceRadius <= OneSampleRadius ? 1 : MaxPunctualSamples);
        /// <summary>
        /// RT ambient occlusion choices: off, low, medium, high. Low and medium are HDRP's RTAO quality levels (1 ray
        /// of 0.5 m, 2 rays of 3 m); HDRP's high is 8 rays of 20 m per pixel, the high here is its own.
        /// </summary>
        public const int AoLevels = 4, AoDefault = 2;
        public const int AoHighSamples = 4;
        public const float AoHighRayLength = 8f, AoHighDenoiserRadius = 0.65f;
        /// <summary>How much RTAO darkens the direct light of lamps (HDRP applies AO to indirect light only, which HPL2 maps do not have).</summary>
        public const float AoDirectLighting = 0.35f;

        /// <summary>
        /// RT reflection choices: off, low, medium, high. HPL2 materials are rough (specular power → smoothness 0.3–0.6),
        /// so the smoothness from which surfaces reflect goes down with the level (HDRP's default 0.9 reflects nothing);
        /// low traces at half resolution.
        /// </summary>
        public const int ReflectionLevels = 4, ReflectionsDefault = 2;
        // Logarithmic slider from HDRP's default ceiling (100) down to its minimum (0.001).
        static float ReflectionClamp(int suppression) => Mathf.Pow(10f, 2f - suppression * 0.05f);
        static readonly float[] ReflectionMinSmoothness = { 1f, 0.55f, 0.45f, 0.35f };
        static readonly float[] ReflectionRayLength = { 0f, 10f, 25f, 50f };

        /// <summary>
        /// RTGI choices: off, low, medium, high (the remaster lighting: on by default). Light bounced from the lamps and
        /// emissive surfaces; low — half resolution with a half resolution denoiser, medium — half resolution with a
        /// second denoiser pass, high — full resolution.
        /// </summary>
        public const int GiLevels = 4, GiDefault = 2;
        /// <summary>
        /// Screen space GI choices (graphics tab, enhanced lighting without RTGI): off, low, medium, high. The same HDRP
        /// component as RTGI, ray marched in the depth buffer: it bounces only the light of what is on screen.
        /// </summary>
        public const int SsgiLevels = 4, SsgiDefault = 2;
        static readonly int[] SsgiRaySteps = { 0, 32, 48, 64 };
        /// <summary>Lights found by the rays (reflections, GI) within this distance of the camera (HDRP: 10 m).</summary>
        public const float LightClusterRange = 40f;
        /// <summary>
        /// The ray tracing structure keeps only objects within this distance of the camera (HDRP culling mode Sphere;
        /// HDRP's default, an extended frustum as deep as the far plane, keeps almost the whole map). Each ray traced
        /// pass (the shadows of every traced light, AO, GI, reflections) costs CPU and GPU by the size of the structure:
        /// on 24_torture_choir_east the frame went from 30–40 to 16–23 ms (docs/RtPerformance.md). Not with path
        /// tracing, which draws the structure itself.
        /// </summary>
        public const float StructureRadius = 50f;

        /// <summary>
        /// Path tracing choices: off, or the samples accumulated while the camera stands still (HDRP's path tracer
        /// starts again whenever the view changes, so a moving camera sees a noisy image), then denoised (OptiX).
        /// It replaces the rasterized lighting: the custom passes (box lights, fog) and the HPL shaders (particles,
        /// halos, Mul decals, water) are not path traced.
        /// </summary>
        public static readonly int[] PathTracingSamples = { 0, 64, 256, 1024 };
        /// <summary>
        /// Layer of the renderers only RTGI sees (HplEnhancedEmission's copies of glowing materials): no camera draws it,
        /// RTAO, RT reflections and path tracing leave it out of their rays.
        /// </summary>
        public const int GiOnlyLayer = 28;
        const int AllButGiOnly = ~(1 << GiOnlyLayer);
        /// <summary>
        /// Layer of the player's hands and the object in them (PlayerHands): excluded from RTGI and optionally from reflections. The lantern's
        /// light is a few cm from its model and the hand, which the rays of the hand's own pixels hit at once: the hands
        /// and the lantern glowed orange (mean of the frame 31 against 20 without RTGI). Still in the acceleration
        /// structure: path tracing draws only what is in it.
        /// </summary>
        public const int HandsLayer = 27;

        /// <summary>The source radius of a shadowed light while it is traced (HPL2 lights have none; candles, lamps).</summary>
        public const float SourceRadius = 0.04f;

        /// <summary>The GPU, the graphics API (DirectX 12) and the pipeline trace rays.</summary>
        public static bool Supported => SystemInfo.supportsRayTracing &&
            (RenderPipelineManager.currentPipeline is HDRenderPipeline hdrp ? hdrp.rayTracingSupported : true);
        /// <summary>The "Ray tracing" lighting is chosen and runs.</summary>
        public static bool Active { get; private set; }
        /// <summary>Index of <see cref="ShadowLights"/>.</summary>
        public static int Shadows { get; private set; }
        /// <summary>RT ambient occlusion: 0 — off, 1..3 — low, medium, high.</summary>
        public static int Ao { get; private set; }
        /// <summary>RT reflections: 0 — off, 1..3 — low, medium, high.</summary>
        public static int Reflections { get; private set; }
        static int s_glintSuppression;
        static bool s_reflectHands;
        static readonly int WaterRtReflectionsId = Shader.PropertyToID("_HplWaterRtReflections");
        /// <summary>RTGI: 0 — off, 1..3 — low, medium, high.</summary>
        public static int Gi { get; private set; }
        /// <summary>Screen space GI in effect: 0 — off, 1..3 — low, medium, high (never with RTGI).</summary>
        public static int ScreenGi { get; private set; }
        /// <summary>Path tracing: index of <see cref="PathTracingSamples"/>, 0 — off.</summary>
        public static int PathTracing { get; private set; }
        /// <summary>Lights without CastShadows in the map (candles) also get ray-traced shadows (remaster).</summary>
        public static bool AllShadows { get; private set; }
        /// <summary>The lantern in the hand casts ray-traced shadows (remaster).</summary>
        public static bool LanternShadows { get; private set; }
        /// <summary>The hand-held lights traced in the last frame (RTX tab, checks).</summary>
        public static int TracedHandLights { get; private set; }
        /// <summary>The lights traced in the last frame, of the shadowed lights whose shadows show in view (RTX tab).</summary>
        public static int TracedLights { get; private set; }
        public static int ShadowedLights { get; private set; }

        static readonly List<(AmnesiaLight light, float score)> s_candidates = new();
        static readonly HashSet<AmnesiaLight> s_traced = new();
        static readonly HashSet<AmnesiaLight> s_hand = new();
        /// <summary>Hand-held lights with a smaller HPL2 radius are glows, never traced.</summary>
        public const float MinHandShadowRadius = 1f;
        /// <summary>HDRP's screen space shadow slots (the pipeline asset, ConfigureHDRP).</summary>
        const int MaxSlots = 16;
        /// <summary>A traced light keeps its slot against one up to this many times more important.</summary>
        const float TracedKeep = 1.25f;
        /// <summary>
        /// A traced light keeps its slot this long (s) after its importance last reached HplLightAnalysis.MinImportance:
        /// a room seen far away through a narrow door is hit only by some of the 16 offsets of the analysis grid (0.2 s
        /// apart), and its lights went in and out of the slots every few frames (the oven room of 00_rainy_hall: its
        /// light came and went). Two of the grid's whole cycles, even when the importance fell to nothing in between. A
        /// held light that no longer shows ranks last, so it only keeps a slot nobody else wants.
        /// </summary>
        const float TracedHold = 6.4f;
        /// <summary>
        /// The slots go by the importance averaged over about this long (s, the grid's whole cycle): one estimate of a far
        /// light varies fourfold with the grid's offset, and with the slots full a far candle of 09_back_hall and a window
        /// light swapped every half second. A light that clearly matters more still wins at once, one out of view loses at once.
        /// </summary>
        const float RankTime = 3.2f;
        static readonly Dictionary<AmnesiaLight, float> s_seen = new();
        static readonly Dictionary<AmnesiaLight, float> s_rank = new();
        static readonly Dictionary<Light, (float radius, int filter)> s_original = new();
        static readonly HashSet<AmnesiaLight> s_minor = new();
        static int s_frame = -1;

        public static void Apply(HplUserSettings s)
        {
            Active = s.lighting == 1 && SystemInfo.supportsRayTracing;
            Shadows = Active ? s.rtShadows : 0;
            Ao = Active ? s.rtAo : 0;
            Reflections = Active ? s.rtReflections : 0;
            s_glintSuppression = s.rtGlintSuppression;
            s_reflectHands = s.rtReflectHands;
            Gi = Active ? s.rtGi : 0;
            ScreenGi = Gi == 0 && s.lightingSet == 1 ? s.ssgi : 0;
            PathTracing = Active ? s.rtPathTracing : 0;
            AllShadows = Shadows > 0 && s.rtAllShadows;
            LanternShadows = Active && s.rtLanternShadows;
            // The next render selects the lights again with the new settings.
            Reselect();
            if (Shadows == 0 && !LanternShadows) ReleaseLights();
        }

        static ScreenSpaceAmbientOcclusion s_ao;
        static ScreenSpaceReflection s_reflection;
        static GlobalIllumination s_gi;
        static LightCluster s_cluster;
        static RayTracingSettings s_settings;
        static UnityEngine.Rendering.HighDefinition.PathTracing s_pathTracing;

        /// <summary>
        /// The ray tracing part of the global settings volume (HplGraphics): RTAO, RT reflections and RTGI. With the classic
        /// lighting the components are inactive (and the cameras render no SSR), so the classic look is unchanged.
        /// </summary>
        public static void ApplyVolume(VolumeProfile profile)
        {
            if (s_ao == null && !profile.TryGet(out s_ao)) s_ao = profile.Add<ScreenSpaceAmbientOcclusion>(true);
            s_ao.active = Ao > 0;
            if (Ao > 0)
            {
                s_ao.layerMask.Override(AllButGiOnly);
                s_ao.rayTracing.Override(true);
                if (Ao < AoLevels - 1) s_ao.quality.Override(Ao - 1);
                else
                {
                    // Custom quality: the values below instead of the asset's high level.
                    s_ao.quality.Override(ScalableSettingLevelParameter.LevelCount);
                    s_ao.rayLength = AoHighRayLength;
                    s_ao.sampleCount = AoHighSamples;
                    s_ao.denoise = true;
                    s_ao.denoiserRadius = AoHighDenoiserRadius;
                }
                s_ao.intensity.Override(1f);
                s_ao.directLightingStrength.Override(AoDirectLighting);
            }

            if (s_reflection == null && !profile.TryGet(out s_reflection))
            {
                s_reflection = profile.Add<ScreenSpaceReflection>();
                // The values below are set through properties (no overrideState of their own).
                s_reflection.SetAllOverridesTo(true);
            }
            ApplyGi(profile);
            ApplyPathTracing(profile);
            if (s_settings == null && !profile.TryGet(out s_settings)) s_settings = profile.Add<RayTracingSettings>();
            s_settings.active = Active && PathTracing == 0;
            s_settings.cullingMode.Override(RTASCullingMode.Sphere);
            s_settings.cullingDistance.Override(StructureRadius);
            s_reflection.active = Reflections > 0;
            // HplWater.shader: the cube-map water writes the transparent prepass and samples the traced reflection
            // while this is 1 (never in path tracing, which draws no custom passes).
            Shader.SetGlobalFloat(WaterRtReflectionsId, Reflections > 0 && PathTracing == 0 ? 1f : 0f);
            if (Reflections == 0) return;
            s_reflection.enabled.Override(true);
            // The water is transparent: its reflections come from the transparent RT pass (supportSSRTransparent).
            s_reflection.enabledTransparent.Override(true);
            s_reflection.layerMask.Override(s_reflectHands ? AllButGiOnly : AllButGiOnly & ~(1 << HandsLayer));
            // Limit bright hits near the lantern before they enter the reflection denoiser's history.
            s_reflection.clampValue = ReflectionClamp(s_glintSuppression);
            s_reflection.tracing.Override(RayCastingMode.RayTracing);
            s_reflection.mode.Override(RayTracingMode.Performance);
            // Custom quality: the values below instead of the asset's quality levels.
            s_reflection.quality.Override(ScalableSettingLevelParameter.LevelCount);
            s_reflection.minSmoothness = ReflectionMinSmoothness[Reflections];
            s_reflection.smoothnessFadeStart = ReflectionMinSmoothness[Reflections] + 0.1f;
            s_reflection.rayLength = ReflectionRayLength[Reflections];
            s_reflection.fullResolution = Reflections > 1;
            s_reflection.denoise = true;
            s_reflection.denoiserRadius = Reflections > 1 ? 0.75f : 0.5f;
        }

        static void ApplyPathTracing(VolumeProfile profile)
        {
            if (s_pathTracing == null && !profile.TryGet(out s_pathTracing)) s_pathTracing = profile.Add<UnityEngine.Rendering.HighDefinition.PathTracing>();
            s_pathTracing.active = PathTracing > 0;
            if (PathTracing == 0) return;
            s_pathTracing.enable.Override(true);
            s_pathTracing.layerMask.Override(AllButGiOnly);
            s_pathTracing.maximumSamples.Override(PathTracingSamples[PathTracing]);
            s_pathTracing.maximumDepth.Override(4);
            s_pathTracing.maximumIntensity.Override(10f);
            // The NVIDIA denoiser of com.unity.rendering.denoising, once the samples are accumulated.
            if (Enum.TryParse("Optix", out HDDenoiserType optix)) s_pathTracing.denoising.Override(optix);
        }

        /// <summary>RTGI or SSGI, and the light cluster the rays of the reflections and of the GI see.</summary>
        static void ApplyGi(VolumeProfile profile)
        {
            if (s_cluster == null && !profile.TryGet(out s_cluster)) s_cluster = profile.Add<LightCluster>();
            s_cluster.active = Active;
            if (Active) s_cluster.cameraClusterRange.Override(LightClusterRange);

            if (s_gi == null && !profile.TryGet(out s_gi))
            {
                s_gi = profile.Add<GlobalIllumination>();
                // The values below are set through properties (no overrideState of their own).
                s_gi.SetAllOverridesTo(true);
            }
            s_gi.active = Gi > 0 || ScreenGi > 0;
            if (!s_gi.active) return;
            s_gi.enable.Override(true);
            if (Gi == 0)
            {
                s_gi.tracing.Override(RayCastingMode.RayMarching);
                s_gi.quality.Override(ScalableSettingLevelParameter.LevelCount);
                s_gi.fullResolutionSS.Override(ScreenGi == 3);
                s_gi.maxRaySteps = SsgiRaySteps[ScreenGi];
                s_gi.denoiseSS = true;
                s_gi.halfResolutionDenoiserSS = ScreenGi == 1;
                s_gi.secondDenoiserPassSS = ScreenGi > 1;
                s_gi.denoiserRadiusSS = 0.75f;
                return;
            }
            s_gi.layerMask.Override(~(1 << HandsLayer));
            s_gi.tracing.Override(RayCastingMode.RayTracing);
            s_gi.mode.Override(RayTracingMode.Performance);
            // Custom quality: the values below instead of the asset's quality levels.
            s_gi.quality.Override(ScalableSettingLevelParameter.LevelCount);
            s_gi.rayLength = 50f;
            s_gi.fullResolution = Gi == 3;
            s_gi.denoise = true;
            s_gi.halfResolutionDenoiser = Gi == 1;
            s_gi.secondDenoiserPass = Gi > 1;
            s_gi.denoiserRadius = 0.66f;
        }

        /// <summary>A transparent mesh thinner than this (m) in some axis is a decal laid on a surface.</summary>
        const float FlatTransparentThickness = 0.02f;

        /// <summary>
        /// Renderers of the HPL shaders (RTXMnesia/*: particles, halos, Mul decals, water) and mesh decals (HDRP/Decal)
        /// have no ray tracing pass: in the acceleration structure the path tracer drew them black (it takes transparent
        /// materials too; the dirt decals covered the floors). They are transparent or decals, so the raster RT
        /// effects never needed them either. So are flat transparent meshes laid on a surface (the blood trails
        /// trail_amnesia_floor, a centimetre above the floor): the rays took the whole quad as solid, and its traced
        /// shadow and occlusion drew a black square on the floor under the blood. Additive unlit meshes
        /// (e.g. the light beams at the cistern entrance) must not occlude either traced rays or shadow maps.
        /// </summary>
        public static void Exclude(Renderer renderer)
        {
            if (renderer == null) return;
            var materials = renderer.sharedMaterials;
            // HDRP SurfaceType.Transparent and BlendingMode.Additive both have serialized value 1.
            if (materials.Length > 0 && Array.TrueForAll(materials, material => material != null &&
                material.shader != null && material.shader.name == "HDRP/Unlit" &&
                material.GetFloat("_SurfaceType") == 1f && material.GetFloat("_BlendMode") == 1f))
            {
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.rayTracingMode = UnityEngine.Experimental.Rendering.RayTracingMode.Off;
                return;
            }
            if (renderer.rayTracingMode == UnityEngine.Experimental.Rendering.RayTracingMode.Off) return;
            // In the mesh's own axes: a trail tilted by 2° and scaled ×2 is 7 cm thick in world axes. A statically
            // batched renderer no longer has its own mesh: the scene processor (RayTracingExclusionProcessor) decided before.
            var size = Vector3.Scale(renderer.localBounds.size, renderer.transform.lossyScale);
            bool flat = !renderer.isPartOfStaticBatch &&
                        Mathf.Min(Mathf.Abs(size.x), Mathf.Min(Mathf.Abs(size.y), Mathf.Abs(size.z))) < FlatTransparentThickness;
            foreach (var material in materials)
                if (material != null && material.shader != null &&
                    (material.shader.name.StartsWith("RTXMnesia/", StringComparison.Ordinal) || material.FindPass("DBufferMesh") >= 0 ||
                     flat && material.HasProperty("_SurfaceType") && material.GetFloat("_SurfaceType") == 1f))
                {
                    renderer.rayTracingMode = UnityEngine.Experimental.Rendering.RayTracingMode.Off;
                    return;
                }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void HookScenes() => UnityEngine.SceneManagement.SceneManager.sceneLoaded += (scene, _) =>
        {
            foreach (var root in scene.GetRootGameObjects())
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) Exclude(renderer);
        };

        /// <summary>The ray tracing settings of <paramref name="s"/> are the applied ones (RTX tab: "applies after OK").</summary>
        public static bool Applied(HplUserSettings s)
        {
            bool active = s.lighting == 1 && SystemInfo.supportsRayTracing;
            if (active != Active) return false;
            return !active || Shadows == s.rtShadows && Ao == s.rtAo && Reflections == s.rtReflections && Gi == s.rtGi &&
                   (Reflections == 0 || s_glintSuppression == s.rtGlintSuppression && s_reflectHands == s.rtReflectHands) &&
                   AllShadows == (s.rtShadows > 0 && s.rtAllShadows) && LanternShadows == s.rtLanternShadows &&
                   PathTracing == s.rtPathTracing;
        }

        /// <summary>Ray tracing and screen space shadows of a camera (HplGraphics, beginContextRendering).</summary>
        public static void ConfigureCamera(Camera camera, HDAdditionalCameraData data, bool mirror)
        {
            bool on = Active && !mirror && Supported;
            if ((camera.cullingMask & ~AllButGiOnly) != 0) camera.cullingMask &= AllButGiOnly;
            if (!data.customRenderingSettings) data.customRenderingSettings = true;
            Override(data, FrameSettingsField.RayTracing, on);
            Override(data, FrameSettingsField.ScreenSpaceShadows, on && Shadows > 0);
            // The asset supports SSR only for these reflections: never ray marched, never with the classic lighting.
            Override(data, FrameSettingsField.SSR, on && Reflections > 0);
            // Likewise SSGI: the ray-traced GI, or the screen space GI of the enhanced lighting without it.
            Override(data, FrameSettingsField.SSGI, on && Gi > 0 || !mirror && ScreenGi > 0);
            if (on && !mirror && (Shadows > 0 || LanternShadows)) SelectLights(camera);
        }

        static void Override(HDAdditionalCameraData data, FrameSettingsField field, bool on)
        {
            data.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)field] = true;
            if (data.renderingPathCustomFrameSettings.IsEnabled(field) != on) data.renderingPathCustomFrameSettings.SetEnabled(field, on);
        }

        /// <summary>
        /// The shadowed lights whose shadows show most get ray-traced shadows (HplLightAnalysis.Importance; a light whose
        /// shadow shows nowhere in view gets none, even with slots left); the lights traced last frame are kept a little
        /// longer so that two lights of about the same share do not swap.
        /// </summary>
        static void SelectLights(Camera camera)
        {
            if (s_frame == Time.frameCount) return;
            s_frame = Time.frameCount;
            // Lights of an unloaded map.
            s_traced.RemoveWhere(l => l == null);
            if (s_seen.Count > 256) { s_seen.Clear(); s_rank.Clear(); }
            if (s_original.Count > s_traced.Count + s_hand.Count)
            {
                var gone = new List<Light>();
                foreach (var hd in s_original.Keys) if (hd == null) gone.Add(hd);
                foreach (var hd in gone) s_original.Remove(hd);
                s_minor.RemoveWhere(l => l == null);
            }
            // The lantern first: it keeps its slot, the map lights share the rest of HDRP's slots.
            int hand = 0;
            foreach (var light in AmnesiaLight.All)
            {
                if (light == null || !light.handHeld) continue;
                // The lantern's second light is a 0.3 m glow of its glass: no shadows worth a slot.
                bool lit = LanternShadows && light.radius >= MinHandShadowRadius && light.isActiveAndEnabled && light.TryGetComponent<Light>(out var handLight) &&
                           handLight.enabled && handLight.intensity > 0f && HplGraphics.Shadows != HplGraphics.ShadowsOff;
                if (lit) { s_hand.Add(light); hand++; }
                SetTraced(light, lit);
            }
            s_hand.RemoveWhere(l => l == null || !l.handHeld || !LanternShadows || !l.isActiveAndEnabled);
            TracedHandLights = hand;
            int max = Mathf.Min(ShadowLights[Shadows], MaxSlots - hand);
            HplLightAnalysis.Update(camera);
            s_candidates.Clear();
            foreach (var light in AmnesiaLight.All)
            {
                if (light == null || light.box || light.handHeld || light.excludeFromLightLevel || !light.isActiveAndEnabled) continue;
                if (!light.castShadows && (!AllShadows || light.noTracedShadows)) continue;
                if (!light.TryGetComponent<Light>(out var unityLight) || !unityLight.enabled || unityLight.intensity <= 0f) continue;
                // Map shadows: the graphics tab's shadow setting (Off: none); the added ones only follow its Off.
                if (light.castShadows ? unityLight.shadows == LightShadows.None : HplGraphics.Shadows == HplGraphics.ShadowsOff) continue;
                float importance = HplLightAnalysis.Importance(light);
                bool traced = s_traced.Contains(light);
                if (importance >= HplLightAnalysis.MinImportance) s_seen[light] = Time.unscaledTime;
                else if (!traced || !s_seen.TryGetValue(light, out float seen) || Time.unscaledTime - seen > TracedHold) continue;
                // Out of view altogether (the player turned away): at once.
                importance = s_rank[light] = importance > 0f && s_rank.TryGetValue(light, out float rank)
                    ? Mathf.Lerp(rank, importance, 1f - Mathf.Exp(-Time.unscaledDeltaTime / RankTime))
                    : importance;
                if (traced) importance *= TracedKeep;
                s_candidates.Add((light, importance));
            }
            s_candidates.Sort((a, b) => b.score.CompareTo(a.score));
            ShadowedLights = s_candidates.Count;
            var chosen = new HashSet<AmnesiaLight>();
            for (int i = 0; i < s_candidates.Count && i < max; i++) chosen.Add(s_candidates[i].light);
            foreach (var light in s_traced)
                if (light != null && !chosen.Contains(light)) SetTraced(light, false);
            foreach (var light in chosen) SetTraced(light, true);
            s_traced.Clear();
            s_traced.UnionWith(chosen);
            TracedLights = chosen.Count;
        }

        static void SetTraced(AmnesiaLight light, bool on)
        {
            if (!light.TryGetComponent<HDAdditionalLightData>(out var hd) || !light.TryGetComponent<Light>(out var unityLight)) return;
            if (!light.castShadows)
            {
                // A light HPL2 drew without shadows: shadows only while traced. HDRP still wants a shadow map for it;
                // the smallest one, rendered once (on demand), costs almost nothing.
                if (on && unityLight.shadows == LightShadows.None)
                {
                    hd.shadowUpdateMode = ShadowUpdateMode.OnDemand;
                    hd.SetShadowResolutionLevel(0);
                    unityLight.shadows = LightShadows.Soft;
                }
                else if (!on && unityLight.shadows != LightShadows.None)
                {
                    unityLight.shadows = LightShadows.None;
                    hd.shadowUpdateMode = ShadowUpdateMode.EveryFrame;
                }
            }
            if (on)
            {
                s_original.TryAdd(unityLight, (unityLight.shapeRadius, hd.filterSizeTraced));
                // Area lights have their size; the enhanced lighting gives its lights their own source radius.
                bool punctual = unityLight.type is LightType.Point or LightType.Spot or LightType.Pyramid or LightType.Box;
                if (punctual)
                    unityLight.shapeRadius = light.tracedSourceRadius >= 0f ? light.tracedSourceRadius : SourceRadius;
                // A dispatch covers the entire image even for a window lighting a small patch in the distance.
                // Use the smoothed share before the selection bonus. Hysteresis keeps the filter from changing
                // on every grid shift. A momentary miss during TracedHold retains the previous quality.
                int samples = punctual ? SamplesFor(unityLight.shapeRadius, Shadows) : ShadowSamples[Shadows];
                if (!AdaptiveShadowSamples || light.handHeld || Shadows < 3) s_minor.Remove(light);
                else if (s_rank.TryGetValue(light, out float share) && share > 0f)
                {
                    if (share < 0.012f) s_minor.Add(light);
                    else if (share > 0.018f) s_minor.Remove(light);
                }
                bool minor = s_minor.Contains(light);
                hd.numRayTracingSamples = minor ? 1 : samples;
                int filter = s_original[unityLight].filter;
                hd.filterSizeTraced = minor && punctual ? Mathf.Min(6, filter) : filter;
                hd.filterTracedShadow = true;
                if (!hd.useRayTracedShadows) hd.useRayTracedShadows = true;
            }
            else
            {
                if (hd.useRayTracedShadows) hd.useRayTracedShadows = false;
                s_minor.Remove(light);
                if (s_original.Remove(unityLight, out var saved))
                {
                    unityLight.shapeRadius = saved.radius;
                    hd.filterSizeTraced = saved.filter;
                }
            }
        }

        /// <summary>The traced lights are chosen again at the next render (the lights of the map changed).</summary>
        public static void Reselect()
        {
            s_frame = -1;
            HplLightAnalysis.Invalidate();
        }

        /// <summary>A light stops being traced now (it is changed or removed by the enhanced lighting).</summary>
        public static void Release(AmnesiaLight light)
        {
            if (light == null || !s_traced.Remove(light)) return;
            SetTraced(light, false);
            s_frame = -1;
        }

        /// <summary>Every light back to its shadow map (RT shadows or the ray tracing lighting turned off).</summary>
        static void ReleaseLights()
        {
            foreach (var light in s_traced) if (light != null) SetTraced(light, false);
            foreach (var light in s_hand) if (light != null) SetTraced(light, false);
            s_traced.Clear();
            s_hand.Clear();
            TracedHandLights = 0;
            s_original.Clear();
            s_minor.Clear();
            TracedLights = ShadowedLights = 0;
        }
    }
}
