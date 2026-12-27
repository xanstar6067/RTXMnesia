using System;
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
}
