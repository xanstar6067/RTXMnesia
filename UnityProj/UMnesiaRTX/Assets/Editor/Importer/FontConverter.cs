using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;
using RTXMnesia.Hpl;
using RTXMnesia.Ui;
using UnityEditor;
using UnityEngine;

namespace RTXMnesia.Importer
{
    /// <summary>
    /// The game's bitmap fonts (.fnt, AngelCode XML) → <see cref="HplFont"/> in Assets/AmnesiaImported/Fonts/&lt;name&gt;.asset,
    /// like cSDLFontData::CreateFromBitmapFile: metrics divided by lineHeight (the x size by base / lineHeight × lineHeight /
    /// base, i.e. also lineHeight). The pages are packed into one atlas
    /// (Textures/&lt;font path&gt;__gui.png, so it gets the GUI import settings). A font is looked up in the language's
    /// RESOURCES folders first (fonts/rus), then anywhere (FileSearcher).
    /// </summary>
    public static class FontConverter
    {
        public const string FontsRoot = AmnesiaPaths.ImportedAssetsRoot + "/Fonts";

        public static HplFont Convert(string fontFile, HplLanguage language, ResourceIndex index, ImportLog log)
        {
            string abs = Find(fontFile, language, index);
            if (abs == null)
            {
                log.Error($"Font '{fontFile}' not found");
                return null;
            }
            string rel = AmnesiaPaths.ToSourceRelative(abs);
            try
            {
                var doc = new XmlDocument();
                doc.Load(abs);
                var root = doc.DocumentElement ?? throw new InvalidDataException("empty file");
                var common = root["common"] ?? throw new InvalidDataException("no common element");
                int lineHeight = HplMath.Atoi(common.GetAttribute("lineHeight"));
                int baseLine = HplMath.Atoi(common.GetAttribute("base"));
                if (lineHeight <= 0 || baseLine <= 0) throw new InvalidDataException("bad lineHeight / base");

                int pageWidth = HplMath.Atoi(common.GetAttribute("scaleW"));
                int pageHeight = HplMath.Atoi(common.GetAttribute("scaleH"));
                var pages = new List<string>();
                foreach (XmlNode n in root["pages"].ChildNodes)
                {
                    if (n is not XmlElement page || page.Name != "page") continue;
                    string pagePath = Path.Combine(Path.GetDirectoryName(abs), page.GetAttribute("file"));
                    pages.Add(pagePath);
                }
                if (pages.Count == 0) throw new InvalidDataException("no pages");
                int columns = pageHeight * pages.Count > 4096 ? Mathf.CeilToInt(Mathf.Sqrt(pages.Count)) : 1;
                int width = pageWidth * columns;
                int height = pageHeight * ((pages.Count + columns - 1) / columns);
                // The Chinese fonts use the same ten pages with separate font definitions.
                string atlasPath = TextureConverter.OutputAssetPath(columns > 1 ? pages[0] : abs, TextureRole.Gui);
                string atlasFile = AmnesiaPaths.ToAbsolute(atlasPath);
                var atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(atlasPath);
                if (columns == 1 || atlas == null || pages.Exists(page => File.GetLastWriteTimeUtc(page) > File.GetLastWriteTimeUtc(atlasFile)))
                {
                    var pixels = new Color32[width * height];
                    for (int p = 0; p < pages.Count; p++)
                    {
                        var page = ImageLoader.Load(pages[p]);
                        if (page.Width != pageWidth || page.Height != pageHeight) throw new InvalidDataException("pages of different sizes");
                        int left = (p % columns) * pageWidth;
                        int top = (p / columns) * pageHeight;
                        for (int row = 0; row < pageHeight; row++)
                            Array.Copy(page.Faces[0], row * pageWidth, pixels, (top + row) * width + left, pageWidth);
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(atlasFile));
                    File.WriteAllBytes(atlasFile, TextureConverter.EncodePng(pixels, width, height));
                    AssetDatabase.ImportAsset(atlasPath, ImportAssetOptions.ForceSynchronousImport);
                    atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(atlasPath);
                }

                var font = ScriptableObject.CreateInstance<HplFont>();
                font.file = rel;
                font.atlas = atlas;
                font.height = lineHeight;
                float h = lineHeight;
                int largest = -1;
                foreach (XmlNode n in root["chars"].ChildNodes)
                {
                    if (n is not XmlElement c || c.Name != "char") continue;
                    int id = HplMath.Atoi(c.GetAttribute("id"));
                    if (id < 0) continue;
                    largest = Mathf.Max(largest, id);
                    int x = HplMath.Atoi(c.GetAttribute("x")), y = HplMath.Atoi(c.GetAttribute("y"));
                    int w = HplMath.Atoi(c.GetAttribute("width")), gh = HplMath.Atoi(c.GetAttribute("height"));
                    int page = HplMath.Atoi(c.GetAttribute("page"));
                    float left = (page % columns) * pageWidth + x;
                    float top = (page / columns) * pageHeight + y;
                    font.glyphs.Add(new HplFont.Glyph
                    {
                        id = id,
                        uv = Rect.MinMaxRect(left / width, 1f - (top + gh) / height, (left + w) / width, 1f - top / height),
                        offset = new Vector2(HplMath.Atoi(c.GetAttribute("xoffset")) / h, HplMath.Atoi(c.GetAttribute("yoffset")) / h),
                        size = new Vector2(w / h, gh / h),
                        advance = HplMath.Atoi(c.GetAttribute("xadvance")) / h,
                    });
                }
                font.lastChar = largest;

                string assetPath = language == null || language.IsRussian
                    ? HplCampaign.ForLanguage(language).AssetPath(FontsRoot + "/" + Path.GetFileNameWithoutExtension(abs) + ".asset")
                    : FontsRoot + "/Localized/" + Path.ChangeExtension(rel.Replace('\\', '/'), ".asset");
                Directory.CreateDirectory(AmnesiaPaths.ToAbsolute(Path.GetDirectoryName(assetPath)));
                var existing = AssetDatabase.LoadAssetAtPath<HplFont>(assetPath);
                if (existing != null)
                {
                    font.name = Path.GetFileNameWithoutExtension(assetPath); // CopySerialized copies m_Name too
                    EditorUtility.CopySerialized(font, existing);
                    UnityEngine.Object.DestroyImmediate(font);
                    font = existing;
                    EditorUtility.SetDirty(font);
                }
                else AssetDatabase.CreateAsset(font, assetPath);
                log.Info($"Font {rel} → {assetPath} ({font.glyphs.Count} glyphs, {pages.Count} pages)");
                return font;
            }
            catch (Exception e)
            {
                log.Error($"{rel}: {e.Message}");
                return null;
            }
        }

        static string Find(string fontFile, HplLanguage language, ResourceIndex index)
        {
            if (string.IsNullOrEmpty(fontFile)) return null;
            if (language != null)
                foreach (string dir in language.resourceDirs)
                {
                    string candidate = Path.Combine(AmnesiaPaths.SourceRoot, dir, Path.GetFileName(fontFile));
                    if (File.Exists(candidate)) return Path.GetFullPath(candidate);
                }
            return index.Find(fontFile);
        }
    }
}
