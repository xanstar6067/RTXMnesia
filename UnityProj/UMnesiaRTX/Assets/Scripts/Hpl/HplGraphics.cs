using System;
using System.Collections.Generic;
using RTXMnesia.Ui;
using RTXMnesia.World;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace RTXMnesia.Hpl
{
    /// <summary>Anti-aliasing of the game cameras (HDRP renders deferred, so MSAA is not available).</summary>
    public enum HplAntialiasing { Off, Fxaa, Smaa, Taa }

    /// <summary>
    /// Applies the graphics part of <see cref="HplUserSettings"/>: screen (mode, resolution, VSync, FPS limit), texture
    /// quality and anisotropy, camera anti-aliasing, shadows, bloom and the blur post effects. The lighting and texture
    /// sets are kept here so that renderers and importers can ask for them.
    /// Settings are applied at startup (before the first scene) and again whenever a map's UI applies them.
    /// Quality settings are only changed in Play: in the editor they would be written to ProjectSettings.
    /// </summary>
    public static class HplGraphics
    {
        public static readonly int[] FpsLimits = { 0, 60, 120, 144, 240, 280, 360 };
        public static readonly int[] AnisotropyLevels = { 1, 2, 4, 8, 16 };
        public static readonly int[] TextureMemoryBudgetsGb = { 1, 2, 3, 4, 6, 8, 10, 12, 16 };
        /// <summary>Shadow choices: off, low, medium, high (cLuxMainMenu_Options shadows + ShadowQuality).</summary>
        public const int ShadowsOff = 0, ShadowsHigh = 3;

        /// <summary>The lighting set: 0 — classic (HPL2 conversion), 1 — enhanced (<see cref="HplEnhancedLighting"/>).</summary>
        public static int Lighting { get; private set; }
        /// <summary>The texture set: 0 — classic, 1 — enhanced PBR, with classic fallback for missing replacements.</summary>
        public static int Textures { get; private set; }
        public static bool EnhancedWater { get; private set; }
        public static HplAntialiasing Antialiasing { get; private set; } = HplAntialiasing.Taa;
        public static int Shadows { get; private set; } = ShadowsHigh;
        /// <summary>cLuxEffect_ImageTrail / cLuxEffect_RadialBlur are drawn (the game logic runs either way).</summary>
        public static bool ImageTrail { get; private set; } = true;
        public static bool RadialBlur { get; private set; } = true;
        public static bool Bloom { get; private set; } = true;
        /// <summary>Lighting, texture set or shadows changed (for systems that build their look from them).</summary>
        public static event Action Changed;

        /// <summary>The frame rate of the title and pause menu (user decision 2026-12-23): static screens do not need more.</summary>
        public const int MenuFpsLimit = 60;
        static bool s_menuFpsLimit;
        static HplUserSettings s_frameRateSettings;

        static GameObject s_volumeObject;
        static VolumeProfile s_profile;
        /// <summary>The global settings volume (created by the first Apply in Play).</summary>
        public static Volume SettingsVolume => s_volumeObject != null ? s_volumeObject.GetComponent<Volume>() : null;
        static UnityEngine.Rendering.HighDefinition.Bloom s_bloom;
        static float s_defaultBloom = -1f;
        static bool s_hooked;
#if UNITY_EDITOR
        static bool s_qualitySaved;
        static int s_savedMipLimit;
        static AnisotropicFiltering s_savedAniso;
        static int s_savedFrameRate;
        static bool s_savedStreaming;
        static float s_savedStreamingBudget;
        static int s_savedStreamingReduction;
#endif

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Startup() => Apply(HplUserSettings.ReadSaved());

        public static void Apply(HplUserSettings s)
        {
            if (s == null) return;
            s.Validate();
            bool changed = Lighting != s.lightingSet || Textures != s.textures || Shadows != s.shadows;
            Lighting = s.lightingSet;
            Textures = s.textures;
            EnhancedWater = s.water == 1;
            Antialiasing = (HplAntialiasing)s.antialiasing;
            Shadows = s.shadows;
            ImageTrail = s.imageTrail;
            RadialBlur = s.radialBlur;
            Bloom = s.bloom;
            HplDlss.Apply(s);
            if (!Application.isPlaying) return;
            HplRayTracing.Apply(s);
            // Soft and contact shadows of the enhanced lighting (the lights get them in its refresh below).
            HplEnhancedShadows.Apply(s);
            HplShadowCache.Apply(s);

            Hook();
            SaveEditorQuality();
            s_frameRateSettings = s;
            ApplyFrameRate();
            // cLuxMainMenu_Options texture quality: High / Medium / Low = full size, half, quarter (mip limit).
            QualitySettings.globalTextureMipmapLimit = 2 - s.textureQuality;
            QualitySettings.streamingMipmapsActive = true;
            QualitySettings.streamingMipmapsMemoryBudget = s.textureMemoryBudgetGb * 1024f;
            QualitySettings.streamingMipmapsMaxLevelReduction = 4;
            int aniso = AnisotropyLevels[s.anisotropy];
            if (aniso <= 1) QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
            else
            {
                // Every texture gets exactly the chosen level (the import sets 8, GUI textures 0).
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
                Texture.SetGlobalAnisotropicFilteringLimits(aniso, aniso);
            }
            ApplyScreen(s);
            ApplyVolume();
            HplHdr.Apply(s);
            foreach (var light in AmnesiaLight.All) ApplyShadows(light);
            // Entries of the overlay may depend on ray tracing, so it is applied again with any change.
            HplEnhancedLighting.Refresh();
            if (changed) Changed?.Invoke();
        }

        /// <summary>
        /// Caps the frame rate at <see cref="MenuFpsLimit"/> while the title screen or the pause menu is open
        /// (HplGameUi); off restores the VSync / FPS limit of the settings last passed to <see cref="Apply"/>.
        /// </summary>
        public static void SetMenuFpsLimit(bool on)
        {
            if (s_menuFpsLimit == on) return;
            s_menuFpsLimit = on;
            if (Application.isPlaying) ApplyFrameRate();
        }

        static void ApplyFrameRate()
        {
            var s = s_frameRateSettings;
            if (s == null) return;
            if (s_menuFpsLimit)
            {
                // VSync off, otherwise its count would override the cap on high refresh rate screens.
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = MenuFpsLimit;
            }
            else
            {
                QualitySettings.vSyncCount = s.vSync ? 1 : 0;
                // Ignored by Unity while VSync is on.
                Application.targetFrameRate = s.fpsLimit > 0 ? s.fpsLimit : -1;
            }
        }

        /// <summary>
        /// Frees HDRP's per-camera data (history buffers of TAA, denoisers, RT shadows/GI/reflections, volumetrics) of
        /// a camera that stays disabled for a while. HDRP never releases disabled Game cameras (HDCamera.CleanUnused),
        /// so a suspended scene's camera kept hundreds of MB at the screen size. The next render recreates the data,
        /// with its history reset. Reflection on HDRP internals: on any mismatch nothing is freed.
        /// </summary>
        public static void ReleaseCameraData(Camera camera)
        {
            if (camera == null) return;
            try
            {
                var type = typeof(HDCamera);
                var cameras = type.GetField("s_Cameras", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as System.Collections.IDictionary;
                var dispose = type.GetMethod("Dispose", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, Type.EmptyTypes, null);
                if (cameras == null || dispose == null) return;
                var keys = new List<object>();
                foreach (System.Collections.DictionaryEntry entry in cameras)
                    if (entry.Value is HDCamera hd && hd.camera == camera) keys.Add(entry.Key);
                foreach (var key in keys)
                {
                    dispose.Invoke(cameras[key], null);
                    cameras.Remove(key);
                }
            }
            catch (Exception e) { Debug.LogWarning("[HplGraphics] Camera data not released: " + e.Message); }
        }

        /// <summary>The window / screen: mode, then the resolution (0 × 0 — the desktop). Not in the editor.</summary>
        static void ApplyScreen(HplUserSettings s)
        {
            if (Application.isEditor) return;
            var mode = s.screenMode switch
            {
                0 => FullScreenMode.ExclusiveFullScreen,
                1 => FullScreenMode.FullScreenWindow,
                _ => FullScreenMode.Windowed,
            };
            var size = s.resolutionWidth > 0 && s.resolutionHeight > 0
                ? new Vector2Int(s.resolutionWidth, s.resolutionHeight) : DesktopResolution();
            if (Screen.width == size.x && Screen.height == size.y && Screen.fullScreenMode == mode) return;
            var refresh = Screen.currentResolution.refreshRateRatio;
            foreach (var r in Screen.resolutions)
                if (r.width == size.x && r.height == size.y && r.refreshRateRatio.value > refresh.value) refresh = r.refreshRateRatio;
            Screen.SetResolution(size.x, size.y, mode, refresh);
        }

        public static Vector2Int DesktopResolution()
        {
            var display = Screen.mainWindowDisplayInfo;
            if (display.width > 0 && display.height > 0) return new Vector2Int(display.width, display.height);
            return new Vector2Int(Screen.currentResolution.width, Screen.currentResolution.height);
        }

        /// <summary>The screen sizes of the display, largest first (refresh rates merged).</summary>
        public static List<Vector2Int> Resolutions()
        {
            var list = new List<Vector2Int>();
            foreach (var r in Screen.resolutions)
            {
                var size = new Vector2Int(r.width, r.height);
                if (!list.Contains(size)) list.Add(size);
            }
            var desktop = DesktopResolution();
            if (desktop.x > 0 && !list.Contains(desktop)) list.Add(desktop);
            var current = new Vector2Int(Screen.width, Screen.height);
            if (current.x > 0 && !list.Contains(current)) list.Add(current);
            list.Sort((a, b) => a.x != b.x ? b.x.CompareTo(a.x) : b.y.CompareTo(a.y));
            return list;
        }

        /// <summary>
        /// The shadows of a map light: off, or the map's ShadowResolution (High) lowered one HDRP tier per step below
        /// High (a light without CastShadows never casts).
        /// </summary>
        public static void ApplyShadows(AmnesiaLight light)
        {
            if (!Application.isPlaying || light == null) return;
            if (!light.castShadows)
            {
                // A fill light's shadows of the level geometry (enhanced lighting) follow only Off.
                if (light.geometryShadows && light.TryGetComponent(out Light fill))
                    fill.shadows = Shadows == ShadowsOff ? LightShadows.None : LightShadows.Soft;
                return;
            }
            var unityLight = light.GetComponent<Light>();
            var hd = light.GetComponent<HDAdditionalLightData>();
            if (unityLight == null) return;
            if (light.baseShadowLevel < 0) light.baseShadowLevel = hd != null ? hd.shadowResolution.level : 2;
            unityLight.shadows = Shadows == ShadowsOff ? LightShadows.None : LightShadows.Soft;
            if (hd != null && Shadows != ShadowsOff)
                hd.SetShadowResolutionLevel(Mathf.Max(0, light.baseShadowLevel - (ShadowsHigh - Shadows)));
        }

        static void Hook()
        {
            if (s_hooked) return;
            s_hooked = true;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
#if UNITY_EDITOR
            Application.quitting += RestoreEditorQuality;
            UnityEditor.EditorApplication.playModeStateChanged -= OnEditorPlayState;
            UnityEditor.EditorApplication.playModeStateChanged += OnEditorPlayState;
#endif
        }

        /// <summary>Anti-aliasing and ray tracing of every game camera (player, menu, fly camera); the water mirrors keep their anti-aliasing.</summary>
        static void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            var mode = Antialiasing switch
            {
                HplAntialiasing.Fxaa => HDAdditionalCameraData.AntialiasingMode.FastApproximateAntialiasing,
                HplAntialiasing.Smaa => HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing,
                HplAntialiasing.Taa => HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing,
                _ => HDAdditionalCameraData.AntialiasingMode.None,
            };
            // The cached shadow maps of the lights near the game camera, redrawn when something moved (enhanced lighting).
            foreach (var camera in cameras)
                if (camera != null && camera.cameraType == CameraType.Game && !HplWaterReflection.IsReflectionCamera(camera))
                {
                    HplShadowCache.Update(camera.transform.position);
                    break;
                }
            foreach (var camera in cameras)
            {
                if (camera == null || camera.cameraType != CameraType.Game || !camera.TryGetComponent<HDAdditionalCameraData>(out var data)) continue;
                bool mirror = HplWaterReflection.IsReflectionCamera(camera);
                // Ray tracing (lighting "Ray tracing", RTX tab); the water mirrors never trace.
                HplRayTracing.ConfigureCamera(camera, data, mirror);
                HplEnhancedShadows.ConfigureCamera(data, mirror);
                if (mirror) continue;
                if (data.antialiasing != mode) data.antialiasing = mode;
                if (mode == HDAdditionalCameraData.AntialiasingMode.SubpixelMorphologicalAntiAliasing)
                    data.SMAAQuality = HDAdditionalCameraData.SMAAQualityLevel.High;
                // DLSS (RTX tab) replaces the anti-aliasing above while it is on.
                HplDlss.ConfigureCamera(camera, data);
            }
        }

        /// <summary>
        /// A global volume over every scene: no HDRP motion blur or depth of field (HPL2 has neither; the motion
        /// blur of HDRP's default profile smeared every turn of the camera), bloom of the default profile or none.
        /// </summary>
        static void ApplyVolume()
        {
            if (s_volumeObject == null)
            {
                s_volumeObject = new GameObject("HPL graphics settings volume") { hideFlags = HideFlags.DontSave };
                UnityEngine.Object.DontDestroyOnLoad(s_volumeObject);
                var volume = s_volumeObject.AddComponent<Volume>();
                volume.isGlobal = true;
                volume.priority = 1000f;
                s_profile = ScriptableObject.CreateInstance<VolumeProfile>();
                s_profile.hideFlags = HideFlags.HideAndDontSave;
                volume.sharedProfile = s_profile;
                s_profile.Add<MotionBlur>(true).intensity.Override(0f);
                s_profile.Add<DepthOfField>(true).focusMode.Override(DepthOfFieldMode.Off);
                s_bloom = s_profile.Add<UnityEngine.Rendering.HighDefinition.Bloom>(true);
            }
            if (s_defaultBloom < 0f)
            {
                s_defaultBloom = 0.2f;
                if (GraphicsSettings.TryGetRenderPipelineSettings<HDRPDefaultVolumeProfileSettings>(out var defaults) &&
                    defaults.volumeProfile != null && defaults.volumeProfile.TryGet<UnityEngine.Rendering.HighDefinition.Bloom>(out var bloom))
                    s_defaultBloom = bloom.intensity.value;
            }
            s_bloom.intensity.Override(Bloom ? s_defaultBloom : 0f);
            HplRayTracing.ApplyVolume(s_profile);
            HplEnhancedShadows.ApplyVolume(s_profile);
            World.HplEnhancedLighting.ApplyVolume(s_profile);
        }

        static void SaveEditorQuality()
        {
#if UNITY_EDITOR
            if (s_qualitySaved) return;
            s_qualitySaved = true;
            s_savedMipLimit = QualitySettings.globalTextureMipmapLimit;
            s_savedAniso = QualitySettings.anisotropicFiltering;
            s_savedFrameRate = Application.targetFrameRate;
            s_savedStreaming = QualitySettings.streamingMipmapsActive;
            s_savedStreamingBudget = QualitySettings.streamingMipmapsMemoryBudget;
            s_savedStreamingReduction = QualitySettings.streamingMipmapsMaxLevelReduction;
#endif
        }

#if UNITY_EDITOR
        static void OnEditorPlayState(UnityEditor.PlayModeStateChange state)
        {
            if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) RestoreEditorQuality();
        }
        /// <summary>Leaving Play in the editor: the project's quality settings as they were.</summary>
        static void RestoreEditorQuality()
        {
            if (!s_qualitySaved) return;
            s_qualitySaved = false;
            QualitySettings.globalTextureMipmapLimit = s_savedMipLimit;
            QualitySettings.anisotropicFiltering = s_savedAniso;
            Application.targetFrameRate = s_savedFrameRate;
            QualitySettings.streamingMipmapsActive = s_savedStreaming;
            QualitySettings.streamingMipmapsMemoryBudget = s_savedStreamingBudget;
            QualitySettings.streamingMipmapsMaxLevelReduction = s_savedStreamingReduction;
        }
#endif
    }
}
