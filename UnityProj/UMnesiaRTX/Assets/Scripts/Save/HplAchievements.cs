using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RTXMnesia.Save
{
    /// <summary>Achievement progress belongs to the profile and survives loading an earlier save.</summary>
    public static class HplAchievements
    {
        public static event Action<string> Earned;

        const string FileName = "achievements.json";
        const string Insanity = "Insanity";
        static readonly string[] Required =
        {
            "Alchemist", "EscapeArtist", "Descendant", "Pipeworker", "Restorer", "Survivor", "Sacrifice",
            "Benefactor", "Illuminatus", "NOPE", "Quitter", "Egotist", "Altruist", "Vacillator",
            "StillAlive", "MasterArchivist", "Masochist",
        };

        [Serializable]
        sealed class Progress
        {
            public List<string> unlocked = new();
            public bool mainNotes, justineNotes;
        }

        static Progress Read()
        {
            var progress = new Progress();
            if (!HplProfiles.ReadJson(FileName, progress, out bool missing) && !missing) return null;
            progress.unlocked ??= new List<string>();
            return progress;
        }

        public static HashSet<string> Unlocked()
        {
            var progress = Read();
            return progress == null ? new HashSet<string>(StringComparer.Ordinal)
                : new HashSet<string>(progress.unlocked, StringComparer.Ordinal);
        }

        public static void Unlock(string id, bool hardModeEnding = false)
        {
            if (Array.IndexOf(Required, id) < 0) return;
            var progress = Read();
            if (progress == null) return;
            int previousCount = progress.unlocked.Count;
            Add(progress, id);
            if (hardModeEnding) Add(progress, "Masochist");
            if (previousCount != progress.unlocked.Count) Save(progress, previousCount);
        }

        public static void CheckNotes(bool justine, int count)
        {
            // LuxJournal::AddNote counts notes only, separately from diaries and quest mementos.
            if (count != (justine ? 9 : 21)) return;
            var progress = Read();
            if (progress == null || (justine ? progress.justineNotes : progress.mainNotes)) return;
            int previousCount = progress.unlocked.Count;
            if (justine) progress.justineNotes = true;
            else progress.mainNotes = true;
            if (progress.mainNotes && progress.justineNotes) Add(progress, "MasterArchivist");
            Save(progress, previousCount);
        }

        static void Add(Progress progress, string id)
        {
            if (progress.unlocked.Contains(id)) return;
            progress.unlocked.Add(id);
            if (!progress.unlocked.Contains(Insanity) && Array.TrueForAll(Required, progress.unlocked.Contains))
                progress.unlocked.Add(Insanity);
        }

        static void Save(Progress progress, int previousCount)
        {
            string path = HplProfiles.File(FileName);
            if (path == null) return;
            string temporary = path + ".tmp";
            try
            {
                File.WriteAllText(temporary, JsonUtility.ToJson(progress, true));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[RTXMnesia] Could not update achievements: {e.Message}");
                return;
            }
            for (int i = previousCount; i < progress.unlocked.Count; i++) Earned?.Invoke(progress.unlocked[i]);
        }
    }
}
