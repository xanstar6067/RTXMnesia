using System;
using System.Collections.Generic;
using RTXMnesia.Hpl;
using RTXMnesia.Save;
using RTXMnesia.ScriptApi;
using UnityEngine;
using UnityEngine.UI;

namespace RTXMnesia.Ui
{
    /// <summary>Shows newly earned achievements across scene loads, including the credits and return to the title.</summary>
    public sealed class HplAchievementToast : MonoBehaviour
    {
        const float Duration = 4f;
        const float Fade = 0.25f;
        const float Width = 280f, Height = 60f;
        static HplAchievementToast s_instance;

        readonly Queue<string> _pending = new();
        HplAchievementCatalog _catalog;
        Canvas _canvas;
        CanvasGroup _panel;
        RawImage _icon;
        HplGuiText _title;
        float _elapsed = Duration;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Subscribe()
        {
            HplAchievements.Earned -= Enqueue;
            HplAchievements.Earned += Enqueue;
        }

        static void Enqueue(string id)
        {
            if (!Application.isPlaying) return;
            if (s_instance == null)
            {
                var root = new GameObject("Achievement notifications", typeof(RectTransform)) { hideFlags = HideFlags.DontSave };
                s_instance = root.AddComponent<HplAchievementToast>();
                DontDestroyOnLoad(root);
            }
            s_instance._pending.Enqueue(id);
        }

        void Awake()
        {
            _catalog = HplAchievementCatalog.Load();
            Build();
            HplProfiles.Changed += Clear;
        }

        void OnDestroy() => HplProfiles.Changed -= Clear;

        void Clear()
        {
            _pending.Clear();
            _elapsed = Duration;
            _canvas.enabled = false;
        }

        void LateUpdate()
        {
            var map = HplMap.Current;
            var font = map != null && map.hud != null ? map.hud.defaultFont : null;
            if (font == null || HplLoadScreen.Active || map.IsChangingMap || map.GameUi?.IsTransitioning == true)
            {
                _canvas.enabled = false;
                return;
            }
            // Count time only while visible, including in paused menus and over the ending credits.
            if (_canvas.enabled) _elapsed += Time.unscaledDeltaTime;
            if (_elapsed >= Duration)
            {
                _canvas.enabled = false;
                if (_pending.Count == 0) return;
                Show(_pending.Dequeue(), map.language?.language ?? HplLanguage.Default, font);
                _elapsed = 0;
            }
            _canvas.enabled = true;
            _panel.alpha = Mathf.Clamp01(Mathf.Min(_elapsed, Duration - _elapsed) / Fade);
        }

        void Show(string id, string language, HplFont font)
        {
            var entries = _catalog?.entries;
            var entry = entries != null ? Array.Find(entries, item => item.id == id) : null;
            string title = entry?.Localized(language)?.title ?? id;
            _icon.texture = entry != null ? Resources.Load<Texture2D>(HplAchievementCatalog.ResourceFolder + entry.icon) : null;
            _icon.enabled = _icon.texture != null;

            const float size = 18f;
            float left = _icon.enabled ? 60f : 12f;
            float availableWidth = Width - left - 12f;
            float width = font.GetLength(Vector2.one * size, title);
            float fittedSize = width > availableWidth ? size * availableWidth / width : size;
            _title.font = font;
            _title.Clear();
            _title.DrawFont(title, new Vector2(left, (Height - fittedSize) * 0.5f),
                Vector2.one * fittedSize, Color.white);
        }

        void Build()
        {
            _canvas = gameObject.AddComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 1100;
            _canvas.enabled = false;
            var scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(800, 600);
            scaler.matchWidthOrHeight = 1f;

            var panel = new GameObject("Achievement card", typeof(RectTransform), typeof(CanvasGroup), typeof(RawImage));
            var rect = panel.GetComponent<RectTransform>();
            rect.SetParent(transform, false);
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one;
            rect.anchoredPosition = new Vector2(-16, -42);
            rect.sizeDelta = new Vector2(Width, Height);
            _panel = panel.GetComponent<CanvasGroup>();
            _panel.blocksRaycasts = false;
            var background = panel.GetComponent<RawImage>();
            background.color = new Color(0.10f, 0.085f, 0.07f, 0.96f);
            background.raycastTarget = false;

            var icon = new GameObject("Unlocked achievement icon", typeof(RectTransform), typeof(RawImage));
            var iconRect = icon.GetComponent<RectTransform>();
            iconRect.SetParent(rect, false);
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0, 1);
            iconRect.anchoredPosition = new Vector2(8, -8);
            iconRect.sizeDelta = new Vector2(44, 44);
            _icon = icon.GetComponent<RawImage>();
            _icon.raycastTarget = false;

            var label = new GameObject("Achievement title", typeof(RectTransform));
            var labelRect = label.GetComponent<RectTransform>();
            labelRect.SetParent(rect, false);
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = labelRect.offsetMax = Vector2.zero;
            _title = label.AddComponent<HplGuiText>();
            _title.raycastTarget = false;
        }
    }
}
