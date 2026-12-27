using System;
using System.Collections.Generic;
using RTXMnesia.Hpl;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;

namespace RTXMnesia.Ui
{
    /// <summary>
    /// The configurable actions of cLuxInputHandler (LuxInputHandler.cpp gvPlayerActions with mbConfigurable) and
    /// their two inputs, written as in default_user_keys.cfg: "Keyboard.W", "MouseButton.LeftMouse". Defaults come
    /// from default_user_keys.cfg (the map's keys config); the user's choice (the key config screen) is kept in
    /// the profile (user_keys.json, as user_keys.cfg of HPL2), without a profile in PlayerPrefs. Gamepad controls use the numeric HPL2 mapping.
    /// </summary>
    public static class HplKeyBindings
    {
        public enum Category { Movement, Actions, Misc }

        public sealed class Action
        {
            public string name;
            public Category category;
            public string primary = "", secondary = "";
        }

        const string PrefsKey = "RTXMnesia.KeyBindings.v1";

        // The order of gvPlayerActions within each category, followed by the port's graphics comparisons.
        static readonly (string name, Category category, string primary, string secondary)[] Defaults =
        {
            ("Forward", Category.Movement, "Keyboard.W", "GamepadAxis.Axis 1.Negative"),
            ("Backward", Category.Movement, "Keyboard.S", "GamepadAxis.Axis 1.Positive"),
            ("Right", Category.Movement, "Keyboard.D", "GamepadAxis.Axis 0.Positive"),
            ("Left", Category.Movement, "Keyboard.A", "GamepadAxis.Axis 0.Negative"),
            ("Lean", Category.Movement, "", "GamepadAxis.Axis 2.Negative"),
            ("LeanRight", Category.Movement, "Keyboard.E", ""),
            ("LeanLeft", Category.Movement, "Keyboard.Q", ""),
            ("Run", Category.Movement, "Keyboard.LeftShift", "GamepadAxis.Axis 2.Positive"),
            ("Crouch", Category.Movement, "Keyboard.LeftControl", "GamepadButton.Button 1"),
            ("Jump", Category.Movement, "Keyboard.Space", "GamepadButton.Button 0"),
            ("Attack", Category.Actions, "MouseButton.RightMouse", "GamepadButton.Button 4"),
            ("Interact", Category.Actions, "MouseButton.LeftMouse", "GamepadButton.Button 5"),
            ("Rotate", Category.Actions, "Keyboard.R", "GamepadButton.Button 9"),
            ("Lantern", Category.Actions, "Keyboard.F", "GamepadButton.Button 2"),
            ("Inventory", Category.Misc, "Keyboard.Tab", "GamepadButton.Button 6"),
            ("Journal", Category.Misc, "Keyboard.J", "GamepadButton.Button 3"),
            ("QuestLog", Category.Misc, "Keyboard.M", ""),
            ("RecentText", Category.Misc, "Keyboard.N", ""),
            ("CrosshairToggle", Category.Misc, "Keyboard.X", ""),
            ("RayTracingToggle", Category.Misc, "Keyboard.C", ""),
            ("LightingToggle", Category.Misc, "Keyboard.L", ""),
            ("TexturesToggle", Category.Misc, "Keyboard.T", ""),
        };

        static List<Action> s_actions;
        static Dictionary<string, Action> s_byName;
        static HplConfig s_defaultsConfig;

        [Serializable]
        sealed class SavedBinding { public string name, primary, secondary; }
        [Serializable]
        sealed class SavedBindings { public bool includesGamepad; public List<SavedBinding> actions = new(); }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            s_actions = null;
            s_byName = null;
            s_defaultsConfig = null;
        }

        /// <summary>The default inputs from default_user_keys.cfg (call when a map with a keys config starts).</summary>
        public static void SetDefaultsConfig(HplConfig keysConfig)
        {
            if (keysConfig == null || s_defaultsConfig == keysConfig) return;
            s_defaultsConfig = keysConfig;
            s_actions = null;
        }

        public static IReadOnlyList<Action> Actions
        {
            get
            {
                Ensure();
                return s_actions;
            }
        }

        public static Action Get(string name)
        {
            Ensure();
            return name != null && s_byName.TryGetValue(name, out var a) ? a : null;
        }

        /// <summary>The default inputs of an action (default_user_keys.cfg, else the built-in table).</summary>
        public static (string primary, string secondary) DefaultInputs(string name)
        {
            foreach (var d in Defaults)
            {
                if (d.name != name) continue;
                string p = d.primary, s = d.secondary;
                if (s_defaultsConfig != null)
                {
                    p = s_defaultsConfig.GetString(name, "Primary", p);
                    s = s_defaultsConfig.GetString(name, "Secondary", s);
                    // The shipped non-SDL2 config has an extra separator for Right.
                    if (s == "GamepadAxis..Axis 0.Positive") s = "GamepadAxis.Axis 0.Positive";
                }
                return (Usable(p) ? p : "", Usable(s) ? s : "");
            }
            return ("", "");
        }

        static bool Usable(string input) => !string.IsNullOrEmpty(input) && (input.StartsWith("Keyboard.", StringComparison.Ordinal) ||
                                                                              input.StartsWith("MouseButton.", StringComparison.Ordinal) ||
                                                                              PadInputs.ContainsKey(input));

        static void Ensure()
        {
            if (s_actions != null) return;
            s_actions = new List<Action>();
            s_byName = new Dictionary<string, Action>(StringComparer.Ordinal);
            foreach (var d in Defaults)
            {
                var (p, s) = DefaultInputs(d.name);
                var a = new Action { name = d.name, category = d.category, primary = p, secondary = s };
                s_actions.Add(a);
                s_byName[a.name] = a;
            }
            try
            {
                // user_keys.cfg of the profile; without a profile (or its file yet) the global choice.
                var saved = new SavedBindings();
                bool read = Save.HplProfiles.ReadJson(ProfileFile, saved, out bool missing);
                // A profile without the file (just created) keeps the defaults.
                if (!read && !missing && PlayerPrefs.HasKey(PrefsKey))
                {
                    saved = JsonUtility.FromJson<SavedBindings>(PlayerPrefs.GetString(PrefsKey));
                    read = true;
                }
                if (read)
                {
                    if (saved != null)
                        foreach (var b in saved.actions)
                            if (b != null && b.name != null && s_byName.TryGetValue(b.name, out var a))
                            {
                                a.primary = b.primary == "" || Usable(b.primary) ? b.primary ?? "" : a.primary;
                                if (saved.includesGamepad || !string.IsNullOrEmpty(b.secondary))
                                    a.secondary = b.secondary == "" || Usable(b.secondary) ? b.secondary ?? "" : a.secondary;
                            }
                }
            }
            catch (ArgumentException) { Debug.LogWarning("[RTXMnesia] Invalid key bindings; using the defaults."); }
        }

        /// <summary>The new inputs of all actions (cLuxMainMenu_KeyConfig::ApplyChanges), saved for the next start.</summary>
        public static void Apply(IEnumerable<(string name, string primary, string secondary)> bindings)
        {
            Ensure();
            foreach (var (name, primary, secondary) in bindings)
                if (s_byName.TryGetValue(name, out var a))
                {
                    a.primary = primary ?? "";
                    a.secondary = secondary ?? "";
                }
            var saved = new SavedBindings { includesGamepad = true };
            foreach (var a in s_actions) saved.actions.Add(new SavedBinding { name = a.name, primary = a.primary, secondary = a.secondary });
            if (!Save.HplProfiles.WriteJson(ProfileFile, saved))
            {
                PlayerPrefs.SetString(PrefsKey, JsonUtility.ToJson(saved));
                PlayerPrefs.Save();
            }
        }

        public const string ProfileFile = "user_keys.json";

        /// <summary>Another profile: its keys are read on the next use.</summary>
        public static void Reload() => s_actions = null;

        /// <summary>The first profile takes over the keys chosen before profiles existed.</summary>
        public static void CopyGlobalToProfile(string profile)
        {
            if (!PlayerPrefs.HasKey(PrefsKey)) return;
            try
            {
                var saved = JsonUtility.FromJson<SavedBindings>(PlayerPrefs.GetString(PrefsKey));
                if (saved != null) Save.HplProfiles.WriteJson(profile, ProfileFile, saved);
            }
            catch (ArgumentException) { }
        }

        // ------------------------------------------------------------------ input state

        public static bool IsHeld(string action) => Check(action, c => c.isPressed, WheelHeld);
        public static bool WasPressed(string action, bool allowMouse = true) =>
            allowMouse ? Check(action, c => c.wasPressedThisFrame, WheelPressed)
                       : Check(action, c => c.device is not Mouse && c.wasPressedThisFrame, _ => false);
        public static bool WasReleased(string action) => Check(action, c => c.wasReleasedThisFrame, _ => false) && !IsHeld(action);

        public static float Strength(string action)
        {
            var a = Get(action);
            return a == null ? 0f : Mathf.Max(Value(a.primary), Value(a.secondary));
        }

        static float Value(string input)
        {
            if (input is "MouseButton.WheelUp" or "MouseButton.WheelDown") return WheelPressed(input) ? 1f : 0f;
            return Control(input)?.ReadValue() ?? 0f;
        }

        static readonly Dictionary<string, Func<Gamepad, ButtonControl>> PadInputs = new()
        {
            ["GamepadButton.Button 0"] = p => p.buttonSouth,
            ["GamepadButton.Button 1"] = p => p.buttonEast,
            ["GamepadButton.Button 2"] = p => p.buttonWest,
            ["GamepadButton.Button 3"] = p => p.buttonNorth,
            ["GamepadButton.Button 4"] = p => p.leftShoulder,
            ["GamepadButton.Button 5"] = p => p.rightShoulder,
            ["GamepadButton.Button 6"] = p => p.selectButton,
            ["GamepadButton.Button 8"] = p => p.leftStickButton,
            ["GamepadButton.Button 9"] = p => p.rightStickButton,
            ["GamepadAxis.Axis 0.Negative"] = p => p.leftStick.left,
            ["GamepadAxis.Axis 0.Positive"] = p => p.leftStick.right,
            ["GamepadAxis.Axis 1.Negative"] = p => p.leftStick.up,
            ["GamepadAxis.Axis 1.Positive"] = p => p.leftStick.down,
            ["GamepadAxis.Axis 2.Positive"] = p => p.leftTrigger,
            ["GamepadAxis.Axis 2.Negative"] = p => p.rightTrigger,
            ["GamepadHat.Hat 0.Left"] = p => p.dpad.left,
            ["GamepadHat.Hat 0.Right"] = p => p.dpad.right,
            ["GamepadHat.Hat 0.Up"] = p => p.dpad.up,
            ["GamepadHat.Hat 0.Down"] = p => p.dpad.down,
        };

        static bool Check(string action, Func<ButtonControl, bool> test, Func<string, bool> wheel)
        {
            var a = Get(action);
            if (a == null) return false;
            return CheckInput(a.primary, test, wheel) || CheckInput(a.secondary, test, wheel);
        }

        static bool CheckInput(string input, Func<ButtonControl, bool> test, Func<string, bool> wheel)
        {
            if (string.IsNullOrEmpty(input)) return false;
            if (input == "MouseButton.WheelUp" || input == "MouseButton.WheelDown") return wheel(input);
            var control = Control(input);
            return control != null && test(control);
        }

        static bool WheelHeld(string input) => WheelPressed(input);

        static bool WheelPressed(string input)
        {
            var mouse = Mouse.current;
            if (mouse == null) return false;
            float y = mouse.scroll.ReadValue().y;
            return input == "MouseButton.WheelUp" ? y > 0f : y < 0f;
        }

        /// <summary>The Input System control of an HPL2 input name, null if unknown or the device is missing.</summary>
        public static ButtonControl Control(string input)
        {
            if (string.IsNullOrEmpty(input)) return null;
            if (input.StartsWith("Keyboard.", StringComparison.Ordinal))
            {
                var keyboard = Keyboard.current;
                if (keyboard == null || !KeyFromName(input.Substring(9), out Key key)) return null;
                return keyboard[key];
            }
            if (input.StartsWith("MouseButton.", StringComparison.Ordinal))
            {
                var mouse = Mouse.current;
                if (mouse == null) return null;
                return input.Substring(12) switch
                {
                    "LeftMouse" => mouse.leftButton,
                    "RightMouse" => mouse.rightButton,
                    "MiddleMouse" => mouse.middleButton,
                    "Button6" => mouse.backButton,
                    "Button7" => mouse.forwardButton,
                    _ => null,
                };
            }
            var pad = Gamepad.current;
            return pad != null && PadInputs.TryGetValue(input, out var resolve) ? resolve(pad) : null;
        }

        /// <summary>The input pressed this frame, in HPL2 notation (the key config's waiting input), else null.</summary>
        public static string PressedInput()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null)
                foreach (var pair in KeyNames)
                    // F1 is reserved for the bug report (Dev.HplBugReport) and cannot be assigned.
                    if (pair.Value != HplBugReportView.OpenKey && keyboard[pair.Value].wasPressedThisFrame) return "Keyboard." + pair.Key;
            var mouse = Mouse.current;
            if (mouse != null)
            {
                if (mouse.leftButton.wasPressedThisFrame) return "MouseButton.LeftMouse";
                if (mouse.rightButton.wasPressedThisFrame) return "MouseButton.RightMouse";
                if (mouse.middleButton.wasPressedThisFrame) return "MouseButton.MiddleMouse";
                if (mouse.backButton.wasPressedThisFrame) return "MouseButton.Button6";
                if (mouse.forwardButton.wasPressedThisFrame) return "MouseButton.Button7";
                float y = mouse.scroll.ReadValue().y;
                if (y > 0f) return "MouseButton.WheelUp";
                if (y < 0f) return "MouseButton.WheelDown";
            }
            var pad = Gamepad.current;
            if (pad != null)
                foreach (var binding in PadInputs)
                    if (binding.Value(pad).wasPressedThisFrame) return binding.Key;
            return null;
        }

        /// <summary>The ButtonNames entry of an input ("Keyboard.LeftShift" → "LeftShift").</summary>
        public static string ButtonName(string input) =>
            string.IsNullOrEmpty(input) ? "" : input.Substring(input.IndexOf('.') + 1);

        static bool KeyFromName(string name, out Key key) => KeyNames.TryGetValue(name, out key);

        // HPL2 key names (Keyboard.cpp StringToKey) → Input System keys (US layout positions).
        static readonly Dictionary<string, Key> KeyNames = BuildKeyNames();

        static Dictionary<string, Key> BuildKeyNames()
        {
            var d = new Dictionary<string, Key>(StringComparer.Ordinal);
            for (char c = 'A'; c <= 'Z'; c++) d[c.ToString()] = Key.A + (c - 'A');
            for (int i = 0; i <= 9; i++)
            {
                d[i.ToString()] = i == 0 ? Key.Digit0 : Key.Digit1 + (i - 1);
                d["KP_" + i] = i == 0 ? Key.Numpad0 : Key.Numpad1 + (i - 1);
            }
            for (int i = 1; i <= 12; i++) d["F" + i] = Key.F1 + (i - 1);
            d["BackSpace"] = Key.Backspace;
            d["Tab"] = Key.Tab;
            d["Return"] = Key.Enter;
            d["Pause"] = Key.Pause;
            d["Space"] = Key.Space;
            d["Quote"] = Key.Quote;
            d["Comma"] = Key.Comma;
            d["Minus"] = Key.Minus;
            d["Period"] = Key.Period;
            d["Slash"] = Key.Slash;
            d["SemiColon"] = Key.Semicolon;
            d["Equals"] = Key.Equals;
            d["LeftBracket"] = Key.LeftBracket;
            d["BackSlash"] = Key.Backslash;
            d["RightBracket"] = Key.RightBracket;
            d["BackQuote"] = Key.Backquote;
            d["Delete"] = Key.Delete;
            d["KP_Period"] = Key.NumpadPeriod;
            d["KP_Divide"] = Key.NumpadDivide;
            d["KP_Multiply"] = Key.NumpadMultiply;
            d["KP_Minus"] = Key.NumpadMinus;
            d["KP_Plus"] = Key.NumpadPlus;
            d["KP_Enter"] = Key.NumpadEnter;
            d["KP_Equals"] = Key.NumpadEquals;
            d["Up"] = Key.UpArrow;
            d["Down"] = Key.DownArrow;
            d["Right"] = Key.RightArrow;
            d["Left"] = Key.LeftArrow;
            d["Insert"] = Key.Insert;
            d["Home"] = Key.Home;
            d["End"] = Key.End;
            d["PageUp"] = Key.PageUp;
            d["PageDown"] = Key.PageDown;
            d["NumLock"] = Key.NumLock;
            d["CapsLock"] = Key.CapsLock;
            d["ScrollLock"] = Key.ScrollLock;
            d["RightShift"] = Key.RightShift;
            d["LeftShift"] = Key.LeftShift;
            d["RightControl"] = Key.RightCtrl;
            d["LeftControl"] = Key.LeftCtrl;
            d["RightAlt"] = Key.RightAlt;
            d["LeftAlt"] = Key.LeftAlt;
            d["LeftSuper"] = Key.LeftMeta;
            d["RightSuper"] = Key.RightMeta;
            d["Print"] = Key.PrintScreen;
            d["Menu"] = Key.ContextMenu;
            return d;
        }
    }
}
