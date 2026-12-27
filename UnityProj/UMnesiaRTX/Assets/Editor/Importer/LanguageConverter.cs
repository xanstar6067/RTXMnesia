using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using RTXMnesia.Hpl;
using RTXMnesia.Ui;
using UnityEditor;
using UnityEngine;

namespace RTXMnesia.Importer
{
    /// <summary>
    /// Game texts → <see cref="HplLanguage"/> asset in Assets/AmnesiaImported/Lang/&lt;language&gt;.asset, updated in place.
    /// Files in HPL2's order (cLuxBase::LoadLanguage), the first entry of a name wins: config/lang_main/&lt;lang&gt;.lang,
    /// config/base_&lt;lang&gt;.lang, then the English ones for anything missing. Text decoding as cLanguageFile::AddFromFile:
    /// [br] → line break and [uNNNN] → character, after UTF-8 decoding.
    /// The .ogg files of the language folder (from its RESOURCES element, e.g. lang/rus) are listed with durations.
    /// </summary>
    public static class LanguageConverter
    {
        public const string LangRoot = AmnesiaPaths.ImportedAssetsRoot + "/Lang";
        /// <summary>The user's choice: Russian, English as the fallback.</summary>
        public const string DefaultLanguage = HplLanguage.Default;
        const string FallbackLanguage = "english";

        /// <summary>
        /// Translation fixes of the port (the original .lang files stay untouched): the tinderbox is «Трутница»
        /// instead of «Огниво» in every inflection (user decision 2026-12-23). Key: "category/entry name".
        /// </summary>
        static readonly Dictionary<string, string> RussianOverrides = new(StringComparer.Ordinal)
        {
            ["MainMenu/HardModeDescription"] = "Враги будут замечать вас быстрее. Трутницы и масло будут встречаться реже. Автосохранение отключено, и на сохранение игры будут тратиться трутницы. Потеряв рассудок, вы погибнете.",
            ["Inventory/ItemName_Tinderbox"] = "Трутница",
            ["Inventory/Tinderboxes"] = "Трутницы",
            ["Game/NoMoreTinderboxes"] = "Трутницы закончились.",
            ["Hints/DarknessDecrease"] = "Осторожно! Стоя в темноте, вы медленно теряете рассудок. Освещайте окружение, используя трутницу, или ищите другие источники света.",
            ["Hints/PickTinderbox"] = "Трутницы используются, чтобы зажигать свечи и другие источники света. Текущее количество трутниц показано в инвентаре ($ButInventory).",
            ["HardModeSaveCost/HardModeSaveCost"] = "На сохранение уйдет следующее количество трутниц: #,",
            ["HardModeSaveCost/HardModeSavePopup"] = "При сохранении следующее количество трутниц будет изъято из инвентаря: #",
        };

        public static string AssetPathFor(string language) => LangRoot + "/" + language + ".asset";

        const string ResourceRoot = AmnesiaPaths.ImportedAssetsRoot + "/Resources/";

        public static string UiAssetPath(string defaultPath, HplLanguage language) =>
            ResourceRoot + language.UiResourceName(Path.GetFileNameWithoutExtension(defaultPath)) + ".asset";

        public static void EnsurePacks()
        {
            if (!File.Exists(AmnesiaPaths.ToAbsolute(ResourceRoot + HplLanguage.PackMarker + ".txt"))) ConvertBatch();
        }

        /// <summary>Regenerates the language packs of both campaigns without rebuilding scenes.</summary>
        [MenuItem("Tools/RTXMnesia/Import/Game texts (language)")]
        public static void ConvertBatch()
        {
            var log = new ImportLog();
            var index = new ResourceIndex(AmnesiaPaths.SourceRoot);
            foreach (var campaign in new[] { HplCampaign.Main, HplCampaign.Justine })
            {
                var menu = ConfigConverter.Convert(campaign.MenuConfig, log, campaign);
                var game = ConfigConverter.Convert(campaign.GameConfig, log, campaign);
                var russian = Convert(DefaultLanguage, log, campaign);
                var english = Convert(FallbackLanguage, log, campaign);
                var chinese = Convert("chinese", log, campaign);
                var englishSound = campaign.IsJustine
                    ? SoundConverter.Convert(log, russian)
                    : SoundConverter.Convert(log, english);

                foreach (var variant in new[] { russian, english, chinese })
                {
                    if (variant == russian) variant.soundBank = campaign.IsJustine ? englishSound : SoundConverter.Convert(log, russian);
                    else variant.soundBank = englishSound;
                    (variant.defaultFont, variant.hintsFont, variant.focusFont) = HudFonts(variant, menu, game, index, log);
                    MenuConverter.Convert(index, variant, menu, log);
                    InventoryConverter.Convert(index, variant, log);
                    JournalConverter.Convert(index, variant, log);
                    LoadScreenConverter.Convert(index, variant, menu, log);
                    EditorUtility.SetDirty(variant);
                }

                foreach (string id in HplLanguage.Supported)
                {
                    if (id == DefaultLanguage || id == FallbackLanguage || id == "chinese") continue;
                    var language = Convert(id, log, campaign);
                    language.defaultFont = english.defaultFont;
                    language.hintsFont = english.hintsFont;
                    language.focusFont = english.focusFont;
                    language.soundBank = englishSound;
                    EditorUtility.SetDirty(language);
                }
            }
            AssetDatabase.SaveAssets();
            log.Save("Game texts");
            if (log.Errors > 0) throw new InvalidOperationException("Language import failed; see AmnesiaImport.log");

            string marker = ResourceRoot + HplLanguage.PackMarker + ".txt";
            File.WriteAllLines(AmnesiaPaths.ToAbsolute(marker), HplLanguage.Supported);
            AssetDatabase.ImportAsset(marker, ImportAssetOptions.ForceSynchronousImport);
        }

        public static (HplFont defaultFont, HplFont hintsFont, HplFont focusFont) HudFonts(
            HplLanguage language, HplConfig menu, HplConfig game, ResourceIndex index, ImportLog log)
        {
            var defaultFont = FontConverter.Convert("game_default.fnt", language, index, log);
            string hints = menu?.GetString("Hints", "DefaultFont") ?? "";
            var hintsFont = FontConverter.Convert(string.IsNullOrEmpty(hints) ? "game_hints.fnt" : hints, language, index, log);
            string focus = game?.GetString("Player_General", "FocusTextFont") ?? "";
            var focusFont = string.IsNullOrEmpty(focus) || focus == "game_default.fnt" ? defaultFont
                : FontConverter.Convert(focus, language, index, log);
            return (defaultFont, hintsFont, focusFont);
        }

        public static HplLanguage Convert(string language, ImportLog log, HplCampaign campaign = null)
        {
            campaign ??= HplCampaign.Main;
            var files = new List<string>
            {
                $"{campaign.LanguageFolder}/{language}.lang",
                $"config/base_{language}.lang",
            };
            if (language != FallbackLanguage)
            {
                files.Add($"{campaign.LanguageFolder}/{FallbackLanguage}.lang");
                files.Add($"config/base_{FallbackLanguage}.lang");
            }

            string assetPath = language == DefaultLanguage ? campaign.AssetPath(AssetPathFor(language))
                : ResourceRoot + HplLanguage.ResourceName(campaign, language) + ".asset";
            var asset = AssetDatabase.LoadAssetAtPath<HplLanguage>(assetPath);
            bool created = asset == null;
            if (created) asset = ScriptableObject.CreateInstance<HplLanguage>();
            asset.language = language;
            asset.campaignId = campaign.Id;
            asset.sourceFiles.Clear();
            asset.categories.Clear();
            asset.voices.Clear();

            var categories = new Dictionary<string, (HplLanguage.Category category, HashSet<string> names)>(StringComparer.Ordinal);
            var resourceDirs = new List<string>();
            int entries = 0, overridden = 0;
            for (int f = 0; f < files.Count; f++)
            {
                string file = Path.Combine(AmnesiaPaths.SourceRoot, files[f]);
                if (!File.Exists(file))
                {
                    if (f < 2) log.Error($"Language file not found: {files[f]}");
                    continue;
                }
                var doc = new XmlDocument();
                try
                {
                    doc.LoadXml(File.ReadAllText(file, Encoding.UTF8));
                }
                catch (XmlException e)
                {
                    log.Error($"{files[f]}: {e.Message}");
                    continue;
                }
                asset.sourceFiles.Add(files[f]);
                var root = doc.DocumentElement;

                // Only the chosen language adds its resource folders (fallbacks are loaded without them).
                if (f < 2)
                {
                    foreach (XmlNode dir in root.SelectNodes("RESOURCES/Directory"))
                    {
                        string path = (dir as XmlElement)?.GetAttribute("Path").Trim('/', '\\');
                        if (!string.IsNullOrEmpty(path) && !resourceDirs.Contains(path)) resourceDirs.Add(path);
                    }
                }

                foreach (XmlNode node in root.SelectNodes("CATEGORY"))
                {
                    if (node is not XmlElement cat) continue;
                    string catName = cat.GetAttribute("Name");
                    if (!categories.TryGetValue(catName, out var c))
                    {
                        c = (new HplLanguage.Category { name = catName }, new HashSet<string>(StringComparer.Ordinal));
                        categories[catName] = c;
                        asset.categories.Add(c.category);
                    }
                    foreach (XmlNode e in cat.SelectNodes("Entry"))
                    {
                        if (e is not XmlElement entry) continue;
                        string name = entry.GetAttribute("Name");
                        if (!c.names.Add(name)) continue;
                        string text = Decode(entry.InnerText);
                        if (language == DefaultLanguage && RussianOverrides.TryGetValue(catName + "/" + name, out string fixedText))
                        {
                            text = fixedText;
                            overridden++;
                        }
                        c.category.entries.Add(new HplLanguage.Entry { name = name, text = text });
                        entries++;
                    }
                }
            }

            // Sound files of the language folders (voices, effects), with durations for timing voice lines.
            int failed = 0;
            asset.resourceDirs.Clear();
            asset.resourceDirs.AddRange(resourceDirs);
            foreach (string dir in resourceDirs)
            {
                string abs = Path.Combine(AmnesiaPaths.SourceRoot, dir);
                if (!Directory.Exists(abs)) continue;
                foreach (string ogg in Directory.EnumerateFiles(abs, "*.ogg", SearchOption.AllDirectories))
                {
                    if (!OggInfo.TryGetDuration(ogg, out float seconds))
                    {
                        failed++;
                        continue;
                    }
                    asset.voices.Add(new HplLanguage.Voice
                    {
                        name = Path.GetFileNameWithoutExtension(ogg).ToLowerInvariant(),
                        file = AmnesiaPaths.ToSourceRelative(ogg),
                        duration = seconds,
                    });
                }
            }
            if (failed > 0) log.Warn($"{failed} .ogg files of the language folders have no readable duration");

            if (created)
            {
                Directory.CreateDirectory(AmnesiaPaths.ToAbsolute(Path.GetDirectoryName(assetPath)));
                AssetDatabase.CreateAsset(asset, assetPath);
            }
            else EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();
            log.Info($"Language {language}: {entries} entries in {asset.categories.Count} categories, {asset.voices.Count} sounds " +
                     $"({string.Join(", ", resourceDirs)}){(overridden > 0 ? $", {overridden} translation overrides" : "")} → {assetPath}");
            if (language == DefaultLanguage && overridden != RussianOverrides.Count)
                log.Warn($"{RussianOverrides.Count - overridden} Russian translation overrides did not match any entry");
            return asset;
        }

        /// <summary>cLanguageFile::AddFromFile text decoding on the raw bytes.</summary>
        static string Decode(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '[')
                {
                    var command = new StringBuilder();
                    int count = 1;
                    while (i + count < s.Length && s[i + count] != ']' && count < 16) command.Append(s[i + count++]);
                    string cmd = command.ToString();
                    if (cmd == "br")
                    {
                        sb.Append('\n');
                        i += count;
                        continue;
                    }
                    if (cmd.Length > 1 && cmd[0] == 'u' && char.IsDigit(cmd[1]))
                    {
                        sb.Append((char)HplMath.Atoi(cmd.Substring(1)));
                        i += count;
                        continue;
                    }
                    sb.Append(c);
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }
}
