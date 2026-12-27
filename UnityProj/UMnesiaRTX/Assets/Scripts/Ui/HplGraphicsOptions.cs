using System;
using System.Collections.Generic;
using RTXMnesia.Hpl;
using UnityEngine;

namespace RTXMnesia.Ui
{
    /// <summary>A choice of a drop-down list; a disabled one (a feature still to come) is shown but cannot be picked.</summary>
    public readonly struct HplComboItem
    {
        public readonly string label;
        public readonly bool enabled;
        public HplComboItem(string label, bool enabled = true) { this.label = label; this.enabled = enabled; }
    }

    /// <summary>
    /// The drop-down lists of the graphics options: their choices and how a choice changes the draft settings.
    /// Texts come from the game's localization (OptionsMenu); what the original menu does not have — the lighting and
    /// texture sets, the screen modes, the FPS limit and the anti-aliasing methods — has its own Russian text.
    /// </summary>
    public static class HplGraphicsOptions
    {
        /// <summary>Translation: category, entry, fallback text.</summary>
        public delegate string Translate(string category, string entry, string fallback);

        /// <summary>The anti-aliasing methods at the start of the image method list (off, FXAA, SMAA, TAA); DLSS follows.</summary>
        const int AaMethods = 4;

        static string Own(Translate t, string ru, string en) => t("RTXMnesiaOptions", en, ru);

        public static bool IsCombo(MenuControl c) => c == MenuControl.Language || c == MenuControl.FocusIconStyle || c >= MenuControl.Lighting && c <= MenuControl.Ssgi;

        /// <summary>DLSS is chosen and runs on this GPU: it replaces the anti-aliasing of the graphics tab.</summary>
        public static bool DlssOn(HplUserSettings s) => s.dlssMode != (int)HplDlssMode.Off && HplDlss.Available;

        public static List<HplComboItem> Items(MenuControl control, HplUserSettings s, Translate t, out int current)
        {
            var items = new List<HplComboItem>();
            current = 0;
            switch (control)
            {
                case MenuControl.FocusIconStyle:
                    items.Add(new HplComboItem(t("OptionsMenu", "FocusIconStyleDefault", "Default")));
                    items.Add(new HplComboItem(t("OptionsMenu", "FocusIconStyleSimple", "Simple")));
                    current = s.simpleFocusIcon ? 1 : 0;
                    break;
                case MenuControl.Language:
                    foreach (string id in HplLanguage.Supported)
                    {
                        if (id == s.language) current = items.Count;
                        items.Add(new HplComboItem(t("Languages", id, id)));
                    }
                    break;
                case MenuControl.Lighting:
                    // The lighting set; ray tracing is a separate switch (ray tracing tab).
                    items.Add(new HplComboItem(Own(t, "Классическое", "Classic")));
                    items.Add(new HplComboItem(Own(t, "Улучшенное", "Enhanced")));
                    current = s.lightingSet;
                    break;
                case MenuControl.Textures:
                    items.Add(new HplComboItem(Own(t, "Классические", "Classic")));
                    items.Add(new HplComboItem(Own(t, "Улучшенные", "Enhanced")));
                    current = s.textures;
                    break;
                case MenuControl.Water:
                    items.Add(new HplComboItem(t("WaterOptions", "Classic", "Классическая")));
                    items.Add(new HplComboItem(t("WaterOptions", "Enhanced", "Улучшенная")));
                    current = s.water;
                    break;
                case MenuControl.Resolution:
                {
                    var sizes = ResolutionChoices(s, out var chosen);
                    foreach (var size in sizes) items.Add(new HplComboItem(size.x + " x " + size.y));
                    current = sizes.IndexOf(chosen);
                    break;
                }
                case MenuControl.ScreenMode:
                    items.Add(new HplComboItem(Own(t, "Полноэкранный", "Fullscreen")));
                    items.Add(new HplComboItem(Own(t, "Окно без рамки", "Borderless window")));
                    items.Add(new HplComboItem(Own(t, "Оконный", "Windowed")));
                    current = s.screenMode;
                    break;
                case MenuControl.FpsLimit:
                    foreach (int fps in HplGraphics.FpsLimits) items.Add(new HplComboItem(fps > 0 ? fps.ToString() : Own(t, "Без ограничений", "Unlimited")));
                    current = Array.IndexOf(HplGraphics.FpsLimits, s.fpsLimit);
                    break;
                case MenuControl.TextureQuality:
                    items.Add(new HplComboItem(t("OptionsMenu", "Low", "Низкое")));
                    items.Add(new HplComboItem(t("OptionsMenu", "Medium", "Среднее")));
                    items.Add(new HplComboItem(t("OptionsMenu", "High", "Высокое")));
                    current = s.textureQuality;
                    break;
                case MenuControl.Anisotropy:
                    foreach (int level in HplGraphics.AnisotropyLevels) items.Add(new HplComboItem(level > 1 ? level + "x" : t("OptionsMenu", "Off", "Выкл")));
                    current = s.anisotropy;
                    break;
                case MenuControl.TextureMemoryBudget:
                    foreach (int gb in HplGraphics.TextureMemoryBudgetsGb) items.Add(new HplComboItem(gb + Own(t, " ГБ", " GB")));
                    current = Array.IndexOf(HplGraphics.TextureMemoryBudgetsGb, s.textureMemoryBudgetGb);
                    break;
                case MenuControl.ImageMethod:
                {
                    // One list for the anti-aliasing and the DLSS modes: the first four are the AA methods, the
                    // rest are DLSS (DLAA, then the scaling modes). Picking an AA method turns DLSS off; DLSS replaces
                    // the AA while it is on, and the earlier AA choice comes back after it is turned off.
                    bool available = HplDlss.Available;
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    items.Add(new HplComboItem("FXAA"));
                    items.Add(new HplComboItem("SMAA"));
                    items.Add(new HplComboItem("TAA"));
                    items.Add(new HplComboItem(Own(t, "DLAA (без масштабирования)", "DLAA (native resolution)"), available));
                    items.Add(new HplComboItem(Own(t, "DLSS: Качество", "DLSS Quality"), available));
                    items.Add(new HplComboItem(Own(t, "DLSS: Баланс", "DLSS Balanced"), available));
                    items.Add(new HplComboItem(Own(t, "DLSS: Производительность", "DLSS Performance"), available));
                    items.Add(new HplComboItem(Own(t, "DLSS: Макс. производительность", "DLSS Ultra Performance"), available));
                    current = DlssOn(s) ? AaMethods - 1 + s.dlssMode : s.antialiasing;
                    break;
                }
                case MenuControl.Shadows:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    items.Add(new HplComboItem(t("OptionsMenu", "Low", "Низкое")));
                    items.Add(new HplComboItem(t("OptionsMenu", "Medium", "Среднее")));
                    items.Add(new HplComboItem(t("OptionsMenu", "High", "Высокое")));
                    current = s.shadows;
                    break;
                case MenuControl.HdrMode:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    items.Add(new HplComboItem(Own(t, "Авто", "Auto")));
                    items.Add(new HplComboItem(t("OptionsMenu", "On", "Вкл")));
                    current = s.hdrMode;
                    break;
                case MenuControl.DlssPreset:
                {
                    // NVIDIA offers each model only for some modes; the others are shown grey.
                    uint allowed = HplDlss.AvailablePresets((HplDlssMode)s.dlssMode);
                    var presets = HplDlss.Presets();
                    foreach (uint p in presets)
                        items.Add(new HplComboItem(p == 0 ? Own(t, "Авто (по выбору NVIDIA)", "Auto (NVIDIA default)") : PresetLabel(p, t), p == 0 || (allowed & p) != 0));
                    current = presets.IndexOf((uint)s.dlssPreset);
                    break;
                }
                case MenuControl.RtShadows:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.ShadowLights.Length; i++)
                        items.Add(new HplComboItem(RtLevel(i, t) + Own(t, " (до ", " (up to ") + HplRayTracing.ShadowLights[i] + Own(t, " источников)", " lights)")));
                    current = s.rtShadows;
                    break;
                case MenuControl.RtAo:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.AoLevels; i++) items.Add(new HplComboItem(RtLevel(i, t)));
                    current = s.rtAo;
                    break;
                case MenuControl.RtReflections:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.ReflectionLevels; i++) items.Add(new HplComboItem(RtLevel(i, t)));
                    current = s.rtReflections;
                    break;
                case MenuControl.RtGi:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.GiLevels; i++) items.Add(new HplComboItem(RtLevel(i, t)));
                    current = s.rtGi;
                    break;
                case MenuControl.RtPathTracing:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.PathTracingSamples.Length; i++)
                        items.Add(new HplComboItem(HplRayTracing.PathTracingSamples[i] + Own(t, " сэмплов на кадр", " samples per frame")));
                    current = s.rtPathTracing;
                    break;
                case MenuControl.Ssgi:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    for (int i = 1; i < HplRayTracing.SsgiLevels; i++) items.Add(new HplComboItem(RtLevel(i, t)));
                    current = s.ssgi;
                    break;
                case MenuControl.RtAllShadows:
                case MenuControl.RtLanternShadows:
                    items.Add(new HplComboItem(t("OptionsMenu", "Off", "Выкл")));
                    items.Add(new HplComboItem(t("OptionsMenu", "On", "Вкл")));
                    current = (control == MenuControl.RtAllShadows ? s.rtAllShadows : s.rtLanternShadows) ? 1 : 0;
                    break;
            }
            current = Mathf.Clamp(current, 0, Mathf.Max(0, items.Count - 1));
            return items;
        }

        /// <summary>The label above a drop-down list.</summary>
        public static string Label(MenuControl control, Translate t) => control switch
        {
            MenuControl.FocusIconStyle => t("OptionsMenu", "FocusIconStyle", "Focus icon style"),
            MenuControl.Language => t("OptionsMenu", "Language", "Language"),
            MenuControl.Lighting => Own(t, "Освещение", "Lighting"),
            MenuControl.HdrMode => "HDR",
            MenuControl.Textures => Own(t, "Текстуры", "Textures"),
            MenuControl.Water => t("WaterOptions", "Water", "Вода"),
            MenuControl.Resolution => t("OptionsMenu", "Resolution", "Разрешение"),
            MenuControl.ScreenMode => t("OptionsMenu", "Screen", "Экран"),
            MenuControl.FpsLimit => Own(t, "Ограничение FPS", "Frame rate limit"),
            MenuControl.TextureQuality => t("OptionsMenu", "TexQuality", "Качество текстур"),
            MenuControl.TextureMemoryBudget => Own(t, "Бюджет видеопамяти", "VRAM budget"),
            MenuControl.Anisotropy => t("OptionsMenu", "Anisotropy", "Анизотропная фильтрация"),
            MenuControl.ImageMethod => Own(t, "Метод", "Method"),
            MenuControl.Shadows => t("OptionsMenu", "Shadows", "Тени"),
            MenuControl.DlssPreset => Own(t, "Модель DLSS", "DLSS model"),
            MenuControl.RtShadows => Own(t, "Тени (трассировка)", "Ray-traced shadows"),
            MenuControl.RtPathTracing => "Path tracing",
            MenuControl.RtAllShadows => Own(t, "Тени от всех источников", "Shadows from all lights"),
            MenuControl.RtLanternShadows => Own(t, "Тени от фонаря", "Lantern shadows"),
            MenuControl.RtGi => Own(t, "Глобальное освещение (RTGI)", "Global illumination (RTGI)"),
            MenuControl.RtReflections => Own(t, "Отражения (трассировка)", "Ray-traced reflections"),
            MenuControl.RtAo => Own(t, "Затенение (RTAO)", "Ambient occlusion (RTAO)"),
            MenuControl.Ssgi => Own(t, "Отражённый свет (SSGI)", "Indirect lighting (SSGI)"),
            _ => "",
        };

        /// <summary>A quality step of a ray tracing effect: low, medium, high, ultra.</summary>
        static string RtLevel(int level, Translate t) => level switch
        {
            1 => t("OptionsMenu", "Low", "Низкое"),
            2 => t("OptionsMenu", "Medium", "Среднее"),
            3 => t("OptionsMenu", "High", "Высокое"),
            _ => Own(t, "Ультра", "Ultra"),
        };

        /// <summary>A DLSS model: its letter and generation (F — the last CNN model, J/K — transformer, L/M — transformer 2).</summary>
        static string PresetLabel(uint preset, Translate t)
        {
            string letter = HplDlss.PresetLetter(preset);
            string kind = letter switch
            {
                "A" or "B" or "C" or "D" or "E" or "F" => "CNN",
                "J" or "K" => Own(t, "трансформер", "Transformer"),
                "L" or "M" => Own(t, "трансформер 2", "Transformer 2"),
                _ => "",
            };
            return kind.Length > 0 ? letter + " (" + kind + ")" : letter;
        }

        /// <summary>Picks a choice of the list (disabled choices are ignored).</summary>
        public static void Set(MenuControl control, HplUserSettings s, int index, Translate t)
        {
            var items = Items(control, s, t, out _);
            if (index < 0 || index >= items.Count || !items[index].enabled) return;
            switch (control)
            {
                // s.lighting is the ray tracing switch, the list is the lighting set.
                case MenuControl.FocusIconStyle: s.simpleFocusIcon = index == 1; break;
                case MenuControl.Language: s.language = HplLanguage.Supported[index]; break;
                case MenuControl.Lighting: s.lightingSet = index; break;
                case MenuControl.Textures: s.textures = index; break;
                case MenuControl.Water: s.water = index; break;
                case MenuControl.Resolution:
                {
                    var sizes = ResolutionChoices(s, out _);
                    s.resolutionWidth = sizes[index].x;
                    s.resolutionHeight = sizes[index].y;
                    break;
                }
                case MenuControl.ScreenMode: s.screenMode = index; break;
                case MenuControl.FpsLimit: s.fpsLimit = HplGraphics.FpsLimits[index]; break;
                case MenuControl.TextureQuality: s.textureQuality = index; break;
                case MenuControl.TextureMemoryBudget: s.textureMemoryBudgetGb = HplGraphics.TextureMemoryBudgetsGb[index]; break;
                case MenuControl.Anisotropy: s.anisotropy = index; break;
                case MenuControl.ImageMethod:
                    if (index < AaMethods)
                    {
                        s.antialiasing = index;
                        s.dlssMode = (int)HplDlssMode.Off;
                    }
                    else
                    {
                        s.dlssMode = index - AaMethods + 1;
                        // A model NVIDIA does not offer for the new mode falls back to its default.
                        if (s.dlssPreset != 0 && (HplDlss.AvailablePresets((HplDlssMode)s.dlssMode) & (uint)s.dlssPreset) == 0) s.dlssPreset = 0;
                    }
                    break;
                case MenuControl.HdrMode: s.hdrMode = index; break;
                case MenuControl.Shadows: s.shadows = index; break;
                case MenuControl.DlssPreset: s.dlssPreset = (int)HplDlss.Presets()[index]; break;
                case MenuControl.RtShadows: s.rtShadows = index; break;
                case MenuControl.RtAo: s.rtAo = index; break;
                case MenuControl.RtReflections: s.rtReflections = index; break;
                case MenuControl.RtGi: s.rtGi = index; break;
                case MenuControl.RtAllShadows: s.rtAllShadows = index == 1; break;
                case MenuControl.RtPathTracing: s.rtPathTracing = index; break;
                case MenuControl.RtLanternShadows: s.rtLanternShadows = index == 1; break;
                case MenuControl.Ssgi: s.ssgi = index; break;
            }
        }

        /// <summary>The display's sizes plus the chosen one (0 × 0 — the desktop) if the display does not list it.</summary>
        static List<Vector2Int> ResolutionChoices(HplUserSettings s, out Vector2Int chosen)
        {
            var sizes = HplGraphics.Resolutions();
            chosen = s.resolutionWidth > 0 ? new Vector2Int(s.resolutionWidth, s.resolutionHeight) : HplGraphics.DesktopResolution();
            if (!sizes.Contains(chosen)) sizes.Insert(0, chosen);
            return sizes;
        }

        /// <summary>The next enabled choice in a direction (arrows on a closed list); the same one if there is none.</summary>
        public static int Step(List<HplComboItem> items, int current, int direction)
        {
            for (int i = current + direction; i >= 0 && i < items.Count; i += direction)
                if (items[i].enabled) return i;
            return current;
        }
    }
}
