using RTXMnesia.ScriptApi;
using UnityEngine;
using UnityEngine.InputSystem;

namespace RTXMnesia.Ui
{
    public enum UiScreen { Menu, Inventory, Journal, Debug, BugReport }

    // Direction and confirm are edge-triggered, just like the keyboard shortcuts.
    internal static class UiInput
    {
        public static bool Start => Gamepad.current?.startButton.wasPressedThisFrame == true;
        public static bool Back => Gamepad.current?.buttonEast.wasPressedThisFrame == true;
        public static bool Accept => Gamepad.current?.buttonSouth.wasPressedThisFrame == true;
        public static bool Skip => Start || Back || Accept;
        public static bool Confirm => Accept || Keyboard.current?.enterKey.wasPressedThisFrame == true ||
            Keyboard.current?.spaceKey.wasPressedThisFrame == true;
        public static bool Up => Keyboard.current?.upArrowKey.wasPressedThisFrame == true ||
            Gamepad.current?.dpad.up.wasPressedThisFrame == true || Gamepad.current?.leftStick.up.wasPressedThisFrame == true;
        public static bool Down => Keyboard.current?.downArrowKey.wasPressedThisFrame == true ||
            Gamepad.current?.dpad.down.wasPressedThisFrame == true || Gamepad.current?.leftStick.down.wasPressedThisFrame == true;
        public static bool Left => Keyboard.current?.leftArrowKey.wasPressedThisFrame == true ||
            Gamepad.current?.dpad.left.wasPressedThisFrame == true || Gamepad.current?.leftStick.left.wasPressedThisFrame == true;
        public static bool Right => Keyboard.current?.rightArrowKey.wasPressedThisFrame == true ||
            Gamepad.current?.dpad.right.wasPressedThisFrame == true || Gamepad.current?.leftStick.right.wasPressedThisFrame == true;
    }

    /// <summary>
    /// Runtime UI owner (cLuxInputHandler's container switching): the shared pause of the world, the screen fade and
    /// the routing of keys to the open screen. The screens themselves live in <see cref="HplMenuScreen"/> (pause /
    /// title menu, options, confirmations), <see cref="HplReadingScreens"/> (inventory, journal) and
    /// <see cref="HplSceneTransition"/> (scene loads). MainMenu's in-game pause is separate from SetPlayerActive /
    /// effect pauses. Runs before device input so neither opening nor closing a screen leaks a click into the world.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public sealed class HplGameUi : MonoBehaviour
    {
        public const string MainMenuScene = "Assets/AmnesiaImported/Levels/main_menu/main/menu_bg.unity";
        public const string FirstLevelScene = "Assets/AmnesiaImported/Levels/maps/main/ch01/00_rainy_hall.unity";

        public bool IsTitleScreen { get; private set; }
        public bool IsPaused { get; private set; }
        public float MenuOpacity { get; private set; }
        public int PauseGeneration { get; private set; }
        public bool IsClosing { get; private set; }
        public bool InventoryOpen { get; internal set; }
        public bool InventoryFromJournal { get; internal set; }
        public bool JournalOpen { get; internal set; }
        public bool ReadingUiOpen => InventoryOpen || JournalOpen;
        public bool DebugOpen { get; private set; }
        public Dev.HplDebugPanel DebugPanel { get; private set; }
        public HplUserSettings Settings { get; internal set; }
        /// <summary>Real render time excluding menu pauses, including pauses with no rendered frames.</summary>
        public double RenderTime => (IsPaused ? _pauseStartedAt : Time.realtimeSinceStartupAsDouble) - _pausedDuration;

        public HplPauseMenu Menu { get; private set; }
        /// <summary>The F1 bug report is being captured or its window is open (<see cref="Dev.HplBugReport"/>).</summary>
        public bool BugReportOpen => _bugReport != null;
        public HplBugReportView BugReportView => _bugView;
        public HplInventory Inventory => _reading?.Inventory;
        public HplJournal Journal => _reading?.Journal;

        // Menu screen state.
        public MenuControl PendingConfirmation => _menuScreen?.PendingConfirmation ?? MenuControl.ConfirmQuit;
        public bool ConfirmingQuit => _menuScreen != null && _menuScreen.ConfirmingQuit;
        public bool ShowingOptions => _menuScreen != null && _menuScreen.ShowingOptions;
        public HplUserSettings DraftSettings => _menuScreen?.DraftSettings;
        public bool IsTransitioning => _transition != null && _transition.IsTransitioning;

        internal HplMap Map => _map;
        /// <summary>The timeScale restored by <see cref="Resume"/>; a scene load sets it to 1 before activation.</summary>
        internal float PreviousTimeScale { get; set; }
        internal static Vector2 PointerPosition => Mouse.current != null ? Mouse.current.position.ReadValue() : Vector2.zero;

        HplMap _map;
        HplMenuScreen _menuScreen;
        HplReadingScreens _reading;
        HplSceneTransition _transition;
        CursorLockMode _previousCursorLock;
        bool _previousCursorVisible, _hudWasEnabled;
        double _pauseStartedAt, _pausedDuration;
        Dev.HplBugReport _bugReport;
        Dev.HplBugReport _recoveryReport;
        bool _deferredF1;
        HplBugReportView _bugView;
        bool _bugPausedWorld, _bugCursorVisible;
        CursorLockMode _bugCursorLock;

        readonly System.Collections.Generic.Queue<string> _clockEvents = new();
        internal System.Collections.Generic.IEnumerable<string> ClockEvents => _clockEvents;
        internal bool WatchingFirstStep { get; private set; }
        internal bool ClockRecovered { get; private set; }
        double _stoppedSince = -1;

        internal void RecordClockEvent(string message)
        {
            if (_clockEvents.Count >= 12) _clockEvents.Dequeue();
            _clockEvents.Enqueue(System.FormattableString.Invariant(
                $"t={Time.realtimeSinceStartupAsDouble:F3} кадр={Time.frameCount} scale={Time.timeScale:G} {message}"));
        }

        internal void WatchFirstStep(bool pauseOnExit)
        {
            WatchingFirstStep = true;
            RecordClockEvent(pauseOnExit ? "Загрузка завершена, запрошена пауза при потере фокуса" : "Загрузка завершена");
        }

        // FixedUpdate cannot repair a stopped clock. Only intervene between load screen exit
        // and the first completed simulation step, never during ordinary play or a scripted fade.
        void CheckArrivalClock()
        {
            if (_map.GameTime > 0f)
            {
                WatchingFirstStep = false;
                RecordClockEvent("Первый шаг карты выполнен");
                return;
            }
            if (Time.timeScale != 0f || _map.IsMenuPaused || _map.IsChangingMap || IsTransitioning ||
                BugReportOpen || IsTitleScreen || World.HplBenchmark.Active || !_map.isActiveAndEnabled ||
                _map != HplMap.Current || _map.player == null || _map.player.UiInputBlocked ||
                (!Application.isFocused && !Application.isBatchMode))
            {
                _stoppedSince = -1;
                return;
            }
            double now = Time.realtimeSinceStartupAsDouble;
            if (_stoppedSince < 0)
            {
                _stoppedSince = now;
                RecordClockEvent("Остановлено время без паузы");
                return;
            }
            if (now - _stoppedSince < 1.0) return;
            ClockRecovered = true;
            RecordClockEvent("Сработало автовосстановление перед первым шагом");
            Debug.LogWarning($"[RTXMnesia] {_map.MapName}: restoring timeScale 0 -> 1 before first simulation step (frame {Time.frameCount})");
            // Snapshot the stalled state now. Neither GPU readback nor file I/O should hold the clock.
            try { _recoveryReport = Dev.HplBugReport.Begin(this, _map); }
            catch (System.Exception e) { Debug.LogError("[RTXMnesia] Could not capture recovery report: " + e); }
            finally
            {
                WatchingFirstStep = false;
                Time.timeScale = 1f;
            }
            RecordClockEvent("Ход времени восстановлен автоматически");
        }

        public void Init(HplMap map, bool titleScreen = false)
        {
            if (_map != null) return;
            _map = map;
            IsTitleScreen = titleScreen;
            Settings = HplUserSettings.Load(map);
            if (Application.isPlaying) Settings.Apply(map);
            Menu = new HplPauseMenu(map, transform, titleScreen);
            _menuScreen = new HplMenuScreen(this, Menu);
            _transition = new HplSceneTransition(this);
            DebugPanel = new Dev.HplDebugPanel(this, map);
            _bugView = new HplBugReportView(map, transform);
            if (!titleScreen) _reading = new HplReadingScreens(this);
            else
            {
                IsPaused = true; MenuOpacity = 0.01f;
                Cursor.lockState = CursorLockMode.None; Cursor.visible = !Menu.HasCursor;
                _menuScreen.Show();
                Hpl.HplGraphics.SetMenuFpsLimit(true);
            }
        }

        void Update()
        {
            if (_recoveryReport != null && _recoveryReport.Ready) SaveRecoveryReport();
            if (WatchingFirstStep) CheckArrivalClock();
            Effects.HplRtxCompare.Update();
            Dev.HplLogBuffer.TrackFrame(Time.unscaledDeltaTime);
            if (_bugReport != null) { UpdateBugReport(); return; }
            _bugView?.UpdateNotice();
            // The load screen between maps takes the input (cLuxInputHandler LoadScreen state).
            if (_map == null || Menu == null || IsTransitioning || HplLoadScreen.Active || HplCredits.Active) return;
            if (!IsTitleScreen && (_map.player == null || !_map.player.readDevices)) return;
            var keyboard = Keyboard.current;
            // F1: the bug report over the game or any screen but the debug panel, a waiting key slot or name typing.
            bool requestReport = (_deferredF1 && _recoveryReport == null) ||
                (keyboard != null && keyboard[HplBugReportView.OpenKey].wasPressedThisFrame);
            if (!DebugOpen && requestReport && !_menuScreen.CapturingInput &&
                (IsPaused || _map.player == null || !_map.player.UiInputBlocked))
            {
                BeginBugReport();
                return;
            }
            if (DebugOpen)
            {
                if (!Settings.debugPanel || (keyboard != null &&
                    (keyboard.backquoteKey.wasPressedThisFrame || keyboard.escapeKey.wasPressedThisFrame))) Resume();
                return;
            }
            if ((!IsPaused || IsTitleScreen) && Settings.debugPanel && keyboard != null && keyboard.backquoteKey.wasPressedThisFrame &&
                !_menuScreen.CapturingInput)
            {
                OpenDebugPanel();
                return;
            }
            // An external input panel (dev_room's clip search) owns typing while gameplay keeps running.
            if (!IsPaused && _map.player != null && _map.player.UiInputBlocked &&
                (keyboard == null || !keyboard.escapeKey.wasPressedThisFrame)) return;
            if (RouteKeys(keyboard)) return;
            // Port-specific graphics comparisons use the same configurable inputs as the other actions.
            if (!IsPaused && !IsTitleScreen)
            {
                if (HplKeyBindings.WasPressed("RayTracingToggle"))
                    Effects.HplRtxCompare.Toggle(Settings, Effects.HplRtxCompare.Comparison.RayTracing, _map.language);
                else if (HplKeyBindings.WasPressed("LightingToggle"))
                    Effects.HplRtxCompare.Toggle(Settings, Effects.HplRtxCompare.Comparison.Lighting, _map.language);
                else if (HplKeyBindings.WasPressed("TexturesToggle"))
                    Effects.HplRtxCompare.Toggle(Settings, Effects.HplRtxCompare.Comparison.Textures, _map.language);
            }
            if (!IsPaused) return;

            MenuOpacity = Mathf.MoveTowards(MenuOpacity, IsClosing ? 0f : 1f, Time.unscaledDeltaTime / Mathf.Max(0.001f, FadeTime()));
            if (InventoryOpen && !IsClosing && MenuOpacity >= 1) InventoryFromJournal = false;
            if (IsClosing && MenuOpacity <= 0f) { FinishClosing(); return; }

            if (ReadingUiOpen) _reading.Update(keyboard);
            else _menuScreen.Update(keyboard);
        }

        /// <summary>Esc, journal keys and Tab (LuxInputHandler.cpp UpdateGameInput / UpdateInventoryInput / UpdateJournalInput).</summary>
        bool RouteKeys(Keyboard keyboard)
        {
            if (keyboard?.escapeKey.wasPressedThisFrame == true || UiInput.Start ||
                (IsPaused && UiInput.Back && !_menuScreen.WaitingForBinding))
            {
                if (!IsPaused) Pause();
                else if (JournalOpen) Journal.ExitPressed(false);
                else if (InventoryOpen) _reading.CloseInventory();
                else _menuScreen.Escape();
                return true;
            }
            // A key config slot waiting for an input takes every key but Esc.
            if (_menuScreen != null && _menuScreen.CapturingInput) return false;
            bool journalKey = HplKeyBindings.WasPressed("Journal"), questKey = HplKeyBindings.WasPressed("QuestLog"),
                 recentKey = HplKeyBindings.WasPressed("RecentText");
            if (journalKey || questKey || recentKey)
            {
                if (JournalOpen) Journal.ExitPressed(true);
                else if (InventoryOpen && journalKey) _reading.OpenJournal(fromInventory: true);
                else if (!IsPaused)
                {
                    if (recentKey) _reading?.OpenRecentText();
                    else _reading?.OpenJournal(questKey ? JournalState.QuestLog : JournalState.Main);
                }
                return true;
            }
            if (HplKeyBindings.WasPressed("Inventory") && (JournalOpen || InventoryOpen || !IsPaused))
            {
                if (JournalOpen) Journal.ExitPressed(true);
                else if (InventoryOpen) _reading.CloseInventory();
                else _reading?.OpenInventory();
                return true;
            }
            return false;
        }

        /// <summary>Fade time of the open screen: journal 1/2 s in, 1/3 s out (cLuxJournal::Update); menu.cfg for the rest.</summary>
        float FadeTime()
        {
            if (JournalOpen) return IsClosing ? 1f / 3f : 0.5f;
            float fallback = IsClosing ? 0.3f : 1f;
            if (_map.menuConfig == null) return fallback;
            return InventoryOpen
                ? _map.menuConfig.GetFloat("Inventory", IsClosing ? "FadeOutTime" : "FadeInTime", fallback)
                : _map.menuConfig.GetFloat("Main", IsClosing ? "MainFadeOutTimeFast" : "MainFadeInTime", fallback);
        }

        // ------------------------------------------------------------------ screens

        public void Pause() { if (!IsTitleScreen) EnterScreen(UiScreen.Menu); }

        /// <summary>cLuxPlayer::SetShowCrosshair(!GetShowCrosshair()) of the CrosshairToggle key, kept in the settings.</summary>
        public void ToggleCrosshair()
        {
            if (Settings == null || _map == null) return;
            Settings.crosshair = !Settings.crosshair;
            if (_map.hud != null) _map.hud.showCrossHair = Settings.crosshair;
            Settings.Save();
        }

        /// <summary>The key config window of the options (null: closed).</summary>
        public HplKeyConfig KeyConfig => _menuScreen?.KeyConfig;
        public void OpenOptions(int tab = -1) { if (IsPaused && !ReadingUiOpen) _menuScreen.OpenOptions(tab); }
        /// <summary>Routes a visible control through the same path as a mouse / keyboard action (also for checks).</summary>
        public bool Choose(MenuControl control) => !IsTransitioning && _menuScreen != null && _menuScreen.Choose(control);
        internal void ReportBenchmarkError(string error) => _menuScreen.ReportBenchmarkError(error);
        /// <summary>The open drop-down list of the graphics options (null: none) and picking one of its choices.</summary>
        public HplMenuCombo OpenCombo => _menuScreen?.OpenCombo;
        public void ChooseComboItem(int item) => _menuScreen?.PickComboItem(item);

        public bool OpenInventory() => _reading != null && _reading.OpenInventory();
        public void CloseInventory() => _reading?.CloseInventory();
        public bool OpenJournal(JournalState state = JournalState.Main, bool fromInventory = false, bool force = false, bool instantExit = false) =>
            _reading != null && _reading.OpenJournal(state, fromInventory, force, instantExit);
        public bool OpenJournalEntry(HplGame.JournalEntry entry, bool narrated, bool instantExit) =>
            _reading != null && _reading.OpenJournalEntry(entry, narrated, instantExit);
        public bool OpenRecentText() => _reading != null && _reading.OpenRecentText();
        public void CloseJournal() { if (JournalOpen) BeginClose(); }

        internal void BeginClose() => IsClosing = true;
        internal bool BeginSceneLoad(string path, bool newGame) => _transition.Begin(path, newGame);
        public bool BeginDebugLoad(Dev.HplDebugProgression.Stage stage)
        {
            if (stage == null || !DebugOpen || !Settings.debugPanel || IsTransitioning || _map.IsChangingMap) return false;
            return _transition.Begin(stage.ScenePath, false, stage);
        }
        /// <summary>A developer snapshot: loaded like a save, then a test session.</summary>
        public bool BeginDebugSnapshot(string file)
        {
            if (!DebugOpen || !Settings.debugPanel || IsTransitioning || _map.IsChangingMap) return false;
            var save = RTXMnesia.Save.HplSaveHandler.ReadFile(file);
            string scene = save != null ? HplMapChange.FindScene(save.mapFile) : null;
            if (scene == null) return false;
            RTXMnesia.Save.HplSaveHandler.BeginLoad(save);
            if (_transition.Begin(scene, false, null, true)) return true;
            RTXMnesia.Save.HplSaveHandler.ClearPending();
            return false;
        }

        public bool OpenDebugPanel()
        {
            if (!Settings.debugPanel || IsTransitioning || _map.IsChangingMap || (!IsTitleScreen && IsPaused)) return false;
            if (IsTitleScreen)
            {
                DebugOpen = true;
                Menu.SetVisible(false);
                Cursor.visible = true;
            }
            else EnterScreen(UiScreen.Debug);
            return true;
        }
        void OnGUI() { if (DebugOpen) DebugPanel?.Draw(); }

        /// <summary>The menu windows (tests): profiles, start game, messages.</summary>
        public HplMenuScreen MenuScreen => _menuScreen;

        /// <summary>The game reset and the campaign's title screen (the hard mode death without a save, Justine's death).</summary>
        public bool ReturnToTitle()
        {
            Menu?.SetVisible(true);
            return BeginSceneLoad(_map.Campaign.MenuScene, false);
        }

        /// <summary>
        /// cLuxSaveHandler::AutoLoad from the game (the hard mode death): the save waits for its map scene; false when
        /// the file or its scene cannot be loaded.
        /// </summary>
        public bool LoadSaveFile(string file)
        {
            var save = file != null ? RTXMnesia.Save.HplSaveHandler.ReadFile(file) : null;
            string scene = save != null ? HplMapChange.FindScene(save.mapFile) : null;
            if (scene == null) return false;
            RTXMnesia.Save.HplSaveHandler.BeginLoad(save);
            Menu?.SetVisible(true);
            if (BeginSceneLoad(scene, false)) return true;
            RTXMnesia.Save.HplSaveHandler.ClearPending();
            return false;
        }
        internal void ShowMenu() => _menuScreen.Show();
        internal void RefreshMenu() => _menuScreen.Refresh();
        internal void RefreshLoading(float alpha) => Menu.RefreshLoading(alpha);

        /// <summary>
        /// Pauses the world for a screen: timeScale 0, HUD hidden, UI input lock. The menu pauses all sound
        /// (cLuxMainMenu::OnEnterContainer); inventory and journal keep ambience / music, fade the physics loops and
        /// the world volume and pause the current voice (cLuxInventory / cLuxJournal::OnEnterContainer).
        /// </summary>
        internal void EnterScreen(UiScreen screen)
        {
            if (IsPaused || _map == null || Menu == null) return;
            PreviousTimeScale = Time.timeScale;
            RecordClockEvent($"Пауза: {screen}");
            _previousCursorLock = Cursor.lockState;
            _previousCursorVisible = Cursor.visible;
            _hudWasEnabled = _map.hud != null && _map.hud.Canvas != null && _map.hud.Canvas.enabled;
            _pauseStartedAt = Time.realtimeSinceStartupAsDouble;
            IsPaused = true;
            InventoryOpen = screen == UiScreen.Inventory;
            JournalOpen = screen == UiScreen.Journal;
            DebugOpen = screen == UiScreen.Debug;
            InventoryFromJournal = false;
            PauseGeneration++;
            MenuOpacity = 0.01f;
            IsClosing = false;
            _map.player?.SetUiInputBlocked(true);
            if (screen == UiScreen.Menu || DebugOpen || screen == UiScreen.BugReport) _map.sound?.SetMenuPaused(true);
            else
            {
                _map.PhysicsWorld?.FadeOutLoopSounds(1f);
                _map.effects?.PlayVoice.SetInventoryPaused(true);
                // cLuxInventory / cLuxJournal::OnEnterContainer: the terror loop stops.
                _map.player?.StopTerrorSound();
                _map.sound?.SetInventoryActive(true);
            }
            // Stops Unity's automatic physics too; HplMap also guards explicit Step calls.
            Time.timeScale = 0f;
            if (_map.hud != null && _map.hud.Canvas != null) _map.hud.Canvas.enabled = false;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = DebugOpen || (screen == UiScreen.Menu ? !Menu.HasCursor : screen == UiScreen.BugReport ? !_bugView.HasCursor : !_reading.HasCursor(screen));
            if (screen == UiScreen.Menu)
            {
                _menuScreen.Show();
                Hpl.HplGraphics.SetMenuFpsLimit(true);
            }
        }

        /// <summary>Switches between inventory and journal inside the same pause, restarting the fade.</summary>
        internal void SwitchReadingScreen(UiScreen screen)
        {
            InventoryOpen = screen == UiScreen.Inventory;
            JournalOpen = screen == UiScreen.Journal;
            IsClosing = false;
            MenuOpacity = 0.01f;
        }

        void FinishClosing()
        {
            if (JournalOpen && Journal.OpenedFromInventory) _reading.ReturnToInventory();
            else Resume();
        }

        public void Resume()
        {
            if (!IsPaused) return;
            if (IsTitleScreen && DebugOpen)
            {
                DebugOpen = false;
                Cursor.visible = !Menu.HasCursor;
                _menuScreen.Show();
                return;
            }
            if (IsTitleScreen) { IsPaused = false; Menu?.SetVisible(false); return; }
            Hpl.HplGraphics.SetMenuFpsLimit(false);
            if (ReadingUiOpen)
            {
                _map.effects?.PlayVoice.SetInventoryPaused(false);
                _map.sound?.SetInventoryActive(false);
                _reading.CloseViews();
            }
            _pausedDuration += Time.realtimeSinceStartupAsDouble - _pauseStartedAt;
            IsPaused = false;
            InventoryOpen = JournalOpen = InventoryFromJournal = DebugOpen = false;
            _menuScreen.Reset();
            MenuOpacity = 0f;
            IsClosing = false;
            Time.timeScale = PreviousTimeScale;
            RecordClockEvent("Пауза снята");
            if (_map != null)
            {
                _map.player?.SetUiInputBlocked(false);
                _map.sound?.SetMenuPaused(false);
                if (_map.hud != null && _map.hud.Canvas != null) _map.hud.Canvas.enabled = _hudWasEnabled;
            }
            Menu?.SetVisible(false);
            Cursor.lockState = _previousCursorLock;
            Cursor.visible = _previousCursorVisible;
        }

        void OnApplicationFocus(bool focused)
        {
            RecordClockEvent(focused ? "Фокус получен" : "Фокус потерян");
            // The credits pause their music themselves (cLuxCredits::AppLostInputFocus).
            if (HplCredits.Active) return;
            if (IsTitleScreen || ReadingUiOpen)
            {
                // The title world and an open inventory / journal stay as they are, but an unfocused
                // application must not keep playing their ambience.
                _map?.sound?.SetMenuPaused(!focused);
                return;
            }
            // Focus returning never resumes gameplay without a deliberate action.
            if (!focused && _map != null && _map.player != null && _map.player.readDevices)
            {
                // The load screen owns the stopped clock. Opening the menu now would
                // save zero as PreviousTimeScale and freeze the map on Resume.
                if (HplLoadScreen.Active) HplLoadScreen.Current.PauseOnExit = true;
                else Pause();
            }
        }

        // ------------------------------------------------------------------ bug report

        void SaveRecoveryReport()
        {
            var report = _recoveryReport;
            _recoveryReport = null;
            try
            {
                report.Write("Автоотчёт. После загрузки время стояло не менее 1 с без паузы. " +
                    "Состояние снято до восстановления timeScale с 0 до 1.", automatic: true);
            }
            catch (System.Exception e) { Debug.LogError("[RTXMnesia] Could not write recovery report: " + e); }
            finally { report.Dispose(); }
        }

        /// <summary>
        /// F1: the state and the screenshot of this frame first (no report window in it yet), then the window. From
        /// the game it pauses the world like the menu; over a menu / inventory / journal it keeps their pause.
        /// </summary>
        public void BeginBugReport()
        {
            if (_bugReport != null || _map == null) return;
            // The HDR pass has one capture slot. Do not overwrite a pending automatic capture.
            _deferredF1 = _recoveryReport != null;
            if (_deferredF1) return;
            _bugView.HideNotice();
            _bugReport = Dev.HplBugReport.Begin(this, _map);
        }

        void UpdateBugReport()
        {
            if (!_bugView.IsOpen)
            {
                if (!_bugReport.Ready) return;
                _bugPausedWorld = !IsPaused;
                _bugCursorLock = Cursor.lockState;
                _bugCursorVisible = Cursor.visible;
                if (_bugPausedWorld) EnterScreen(UiScreen.BugReport);
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = !_bugView.HasCursor;
                _bugView.Open(_bugReport.Screenshot == null);
                return;
            }
            var choice = _bugView.Update();
            if (choice == HplBugReportView.Choice.None) return;
            string folder = null;
            if (choice == HplBugReportView.Choice.Ok)
            {
                try { folder = _bugReport.Write(_bugView.Comment); }
                catch (System.Exception e)
                {
                    Debug.LogError("[RTXMnesia] Could not write the bug report: " + e);
                    _bugView.ShowError(e.Message);
                    return;
                }
            }
            CloseBugReport(folder);
        }

        void CloseBugReport(string folder)
        {
            _bugReport.Dispose();
            _bugReport = null;
            _bugView.Close(folder);
            if (_bugPausedWorld) Resume();
            else
            {
                Cursor.lockState = _bugCursorLock;
                Cursor.visible = _bugCursorVisible;
            }
            _bugPausedWorld = false;
        }

        // Includes stopping Play, disabling the level and unloading the scene.
        void OnDisable()
        {
            if (_recoveryReport != null) SaveRecoveryReport();
            if (_bugReport != null) CloseBugReport(null);
            // The benchmark temporarily suspends this entire world, including the open options draft.
            if (!World.HplBenchmark.Active) Resume();
        }

        void OnDestroy()
        {
            DebugPanel?.ReleasePlan();
            // Leaving the title screen ends its frame rate cap (its Resume keeps it while the screen lives).
            Hpl.HplGraphics.SetMenuFpsLimit(false);
            Menu?.Destroy();
            _bugView?.Destroy();
            _reading?.DestroyViews();
        }
    }
}
