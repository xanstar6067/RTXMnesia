using System;
using System.Collections.Generic;
using RTXMnesia.Hpl;
using UnityEngine;

namespace RTXMnesia.Ui
{
    [Serializable]
    internal sealed class HplAchievementCatalog
    {
        internal const string ResourceFolder = "HplAchievements/";

        [Serializable]
        internal sealed class Text
        {
            public string language, title, description;
        }

        [Serializable]
        internal sealed class Entry
        {
            public string id, icon, lockedIcon;
            public bool hidden;
            public Text[] texts;

            public Text Localized(string language)
            {
                foreach (var text in texts)
                    if (text.language == language) return text;
                foreach (var text in texts)
                    if (text.language == "english") return text;
                return null;
            }
        }

        public Entry[] entries;

        public static HplAchievementCatalog Load()
        {
            var file = Resources.Load<TextAsset>(ResourceFolder + "Catalog");
            return file != null ? JsonUtility.FromJson<HplAchievementCatalog>(file.text) : null;
        }
    }

    public sealed partial class HplPauseMenu
    {
        internal const int AchievementsPerPage = 6;
        readonly Dictionary<string, Texture2D> _achievementIcons = new();

        string AchievementsTitle => OwnText("Достижения", "Achievements");

        void DrawAchievements(HplMenuExtras extras)
        {
            var window = new Rect(58, 76, 684, 449);
            Window(window, AchievementsTitle);
            var entries = extras.achievementCatalog?.entries;
            int total = entries?.Length ?? 0;
            int page = extras.achievementPage;
            int pageCount = Mathf.CeilToInt(total / (float)AchievementsPerPage);
            if (total == 0)
            {
                Draw(_guiText, OwnText("Каталог достижений недоступен", "Achievement catalog unavailable"),
                    new Vector2(400, 267), Vector2.one * 18, Color.white, HplFontAlign.Center);
            }
            else
            {
                int unlocked = 0;
                foreach (var entry in entries) if (extras.unlockedAchievements.Contains(entry.id)) unlocked++;
                Draw(_guiText, OwnText("Открыто", "Unlocked") + $" {unlocked} / {total}",
                    new Vector2(714, 103), Vector2.one * 16, Color.white, HplFontAlign.Right);
                int first = page * AchievementsPerPage;
                for (int i = first; i < Mathf.Min(first + AchievementsPerPage, total); i++)
                {
                    int slot = i - first;
                    DrawAchievement(entries[i], extras.unlockedAchievements.Contains(entries[i].id),
                        new Rect(82 + (slot % 2) * 322, 138 + (slot / 2) * 106, 314, 96));
                }
                _disabled = page == 0;
                SkinButton(new Rect(82, 479, 82, 28), "<", MenuControl.AchievementPrevious);
                _disabled = page + 1 >= pageCount;
                SkinButton(new Rect(219, 479, 82, 28), ">", MenuControl.AchievementNext);
                _disabled = false;
                Draw(_guiText, $"{page + 1} / {pageCount}", new Vector2(191, 485),
                    Vector2.one * SkinFontSize, Color.white, HplFontAlign.Center);
            }
            SkinButton(new Rect(608, 479, 110, 28), OwnText("Назад", "Back"), MenuControl.AchievementBack);
        }

        void DrawAchievement(HplAchievementCatalog.Entry entry, bool unlocked, Rect rect)
        {
            Piece(null, rect, unlocked ? new Color(0.39f, 0.32f, 0.18f, 0.37f) : new Color(0, 0, 0, 0.28f));
            string icon = unlocked ? entry.icon : entry.lockedIcon;
            if (!_achievementIcons.TryGetValue(icon, out var texture))
            {
                texture = Resources.Load<Texture2D>(HplAchievementCatalog.ResourceFolder + icon);
                _achievementIcons.Add(icon, texture);
            }
            if (texture != null)
            {
                Piece(null, new Rect(rect.x + 8, rect.y + 8, 52, 52), Color.white);
                _pieces[_pieceIndex - 1].texture = texture;
            }
            var localized = entry.Localized(_map.language?.language ?? HplLanguage.Default);
            bool hidden = !unlocked && entry.hidden;
            string title = hidden ? OwnText("Скрытое достижение", "Hidden achievement") : localized?.title ?? entry.id;
            string description = hidden ? OwnText("Описание откроется после получения.", "Details will be revealed when unlocked.")
                : localized?.description ?? "";
            var position = rect.position + new Vector2(70, 9);
            Color titleColor = unlocked ? Highlight : Color.white;
            Draw(_guiText, title, position, Vector2.one * 16, titleColor);
            var size = Vector2.one * (SkinFontSize - 1);
            var rows = _guiText.font?.GetWordWrapRows(rect.width - 80, size, description) ?? new List<string> { description };
            for (int i = 0; i < rows.Count; i++)
                Draw(_guiText, rows[i], position + new Vector2(0, 22 + i * 14), size, Color.white);
        }
    }
}
