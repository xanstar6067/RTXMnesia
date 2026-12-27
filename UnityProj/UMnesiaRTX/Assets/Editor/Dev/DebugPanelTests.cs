using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using RTXMnesia.Dev;
using RTXMnesia.Hpl;
using RTXMnesia.Importer;
using RTXMnesia.Player;
using RTXMnesia.Save;
using RTXMnesia.ScriptApi;
using RTXMnesia.Ui;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    [InitializeOnLoad]
    public static class DebugPanelTests
    {
        const string Pending = "RTXMnesia.DebugPanelTests.PlayPending", Started = "RTXMnesia.DebugPanelTests.Started";
        static DebugPanelTests()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (!SessionState.GetBool(Pending, false)) return;
                if (state == PlayModeStateChange.EnteredPlayMode) new GameObject("Debug panel verification").AddComponent<HplDebugPanelProbe>();
                else if (state == PlayModeStateChange.EnteredEditMode)
                {
                    SessionState.SetBool(Pending, false);
                    EditorApplication.Exit(SessionState.GetInt(HplDebugPanelProbe.ExitCodeKey, 1));
                }
            };
            EditorApplication.update += () =>
            {
                if (!SessionState.GetBool(Pending, false) || EditorApplication.timeSinceStartup - SessionState.GetFloat(Started, 0) <= 300) return;
                Debug.LogError("Debug panel Play check timed out");
                SessionState.SetBool(Pending, false);
                EditorApplication.Exit(1);
            };
        }

        // No -quit: entering and leaving Play mode controls the batch process lifetime.
        public static void RunPlayBatch()
        {
            EditorSceneManager.OpenScene(HplGameUi.MainMenuScene);
            SessionState.SetInt(HplDebugPanelProbe.ExitCodeKey, 1);
            SessionState.SetFloat(Started, (float)EditorApplication.timeSinceStartup);
            SessionState.SetBool(Pending, true);
            EditorApplication.EnterPlaymode();
        }

        [MenuItem("Tools/RTXMnesia/Tests/Debug panel")]
        public static void RunBatch()
        {
            float volume = AudioListener.volume;
            AudioListener.volume = 0;
            int checks = 0;
            void Check(bool value, string message)
            {
                if (!value) throw new InvalidOperationException(message);
                checks++;
            }
            var physics = Physics.simulationMode;
            float timeScale = Time.timeScale;
            var cursor = Cursor.lockState;
            bool visible = Cursor.visible;
            string report = Path.GetFullPath("Logs/DebugPanelCheck.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(report));
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                HplGame.Reset();
                Check(!new HplUserSettings().debugPanel, "Panel must default to off");
                var stages = HplDebugProgression.AvailableStages();
                Check(stages.Select(s => s.MapName).Distinct().Count() == 38, "All 37 game maps and dev_room must be listed");
                var bank = Resources.Load<HplInventoryAssets>(HplInventoryAssets.ResourceName);
                Check(bank != null, "Imported item definitions missing");
                foreach (var stage in stages)
                {
                    Check(File.Exists(stage.ScenePath), "Scene missing: " + stage.ScenePath);
                    Check(stage.Items.Select(i => i.Name).Distinct().Count() == stage.Items.Count, "Duplicate items: " + stage.Label);
                    string source = Path.Combine(AmnesiaPaths.SourceRoot, stage.ScenePath.Substring("Assets/AmnesiaImported/Levels/".Length).Replace(".unity", ".map"));
                    var localItems = File.Exists(source) ? XDocument.Load(source).Descendants("Entity").Select(e => (string)e.Attribute("Name")).ToHashSet() : new System.Collections.Generic.HashSet<string>();
                    if (stage.StartArea != "")
                        Check(File.Exists(source) && XDocument.Load(source).Descendants("Area").Any(a =>
                                  (string)a.Attribute("AreaType") == "PlayerStart" && (string)a.Attribute("Name") == stage.StartArea),
                              "Start area missing: " + stage.MapName + " / " + stage.StartArea);
                    foreach (var item in stage.Items)
                    {
                        Check(item.File == "stone_hammer_chipper.ent" || bank.Item(item.File) != null, "Item definition missing: " + item.File);
                        Check(!localItems.Contains(item.Name), "Local puzzle item granted: " + stage.MapName + " / " + item.Name);
                    }
                }
                HplDebugProgression.Stage Stage(string map, string variant = "Первый вход") => stages.Single(s => s.MapName == map && s.Variant == variant);
                Check(!Stage("12_storage").Items.Any(i => i.Name.StartsWith("hand_drill_part")), "Storage must retain drill puzzle");
                Check(Stage("13_machine_room").Items.Count(i => i.Name.StartsWith("guiding_rod")) == 3, "Machine room requires three external rods");
                Check(!Stage("15_prison_south").Items.Any(i => i.Name == "stone_hammer_chipper"), "South prison must retain hammer puzzle");
                Check(Stage("15_prison_north").Items.Any(i => i.Name == "stone_hammer_chipper"), "North prison needs hammer from south");
                Check(Stage("04_wine_cellar_lab", "С реагентами из винного погреба").Items.Count == 4, "Lab return needs chemicals, not its local jar");
                Check(Stage("27_torture_chancel_redux").Items.Count(i => i.Name.StartsWith("OrbPiece_")) == 6, "Final chancel requires all six external pieces");

                Check(Stage("02_entrance_hall").StartArea == "PlayerStartArea_4", "02 first entry is the door from the old archives");
                var hall = Stage("02_entrance_hall");
                HplGame.Reset();
                HplDebugSession.Start(hall, false);
                EditorSceneManager.OpenScene(hall.ScenePath);
                var visitor = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
                var hallMap = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                Invoke(visitor, "Awake"); hallMap.Build(); Invoke(visitor, "Start");
                visitor.readDevices = false;
                hallMap.Begin();
                var door = hallMap.GetPlayerStart("PlayerStartArea_4").transform.position;
                Check(Vector3.Distance(visitor.Body.FeetPosition, door) < 1f, "Player did not start at the door from the old archives");

                // Real map, player, enemy, pause and inventory; scripts run their normal first-entry path.
                var entry = Stage("19_morgue");
                HplGame.Reset();
                HplDebugSession.Start(entry, false);
                EditorSceneManager.OpenScene(entry.ScenePath);
                var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
                Invoke(player, "Awake"); Invoke(player, "Start");
                player.readDevices = false;
                var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                map.Build(); map.Begin();
                var ui = map.gameObject.AddComponent<HplGameUi>(); ui.Init(map);
                typeof(HplMap).GetProperty(nameof(HplMap.GameUi)).SetValue(map, ui);
                Check(HplDebugSession.Active && !map.disableAutoSaves, "Debug entry must allow autosaves before level OnEnter");
                Check(HplGame.HasType("Lantern") && HplGame.Items.Single(i => i.type == "LampOil").count == 5 && player.tinderboxes == 15 && player.lampOil == 100, "Starter supplies");
                Check(map.Script.HasUseItemCallback("handdrill", "AreaCorpseHead") && HplGame.GetItem("handdrill") != null, "Morgue drill must be usable");
                Check(HplGame.GetItem("copper_tube_1") == null, "Morgue copper tube must remain local");
                int count = HplGame.Items.Count;
                HplDebugSession.Supply(map); HplDebugSession.Supply(map);
                Check(HplGame.Items.Count == count && HplGame.Items.Single(i => i.type == "LampOil").count == 5, "Refill must be idempotent");
                ui.Settings.debugPanel = false;
                Check(!ui.OpenDebugPanel(), "Disabled panel opened");
                ui.Settings.debugPanel = true;
                float before = Time.timeScale;
                Check(ui.OpenDebugPanel() && ui.DebugOpen && ui.IsPaused && player.UiInputBlocked && Time.timeScale == 0, "Panel must pause world and block player input");
                ui.Resume();
                Check(!ui.DebugOpen && !ui.IsPaused && !player.UiInputBlocked && Time.timeScale == before, "Panel close must restore input and clock");
                ui.Pause(); ui.OpenOptions(0);
                Check(ui.Choose(MenuControl.DebugPanel) && !ui.DraftSettings.debugPanel, "Settings checkbox must toggle draft");
                ui.Resume();
                HplDebugSession.DisableEnemyAI = true;
                Check(HplDebugSession.EnemiesPaused, "AI switch did not apply");
                var enemy = map.Enemies.First();
                enemy.SetActive(true);
                Vector3 position = enemy.Body.Position;
                enemy.AlertOfPlayerPresence();
                for (int i = 0; i < 30; i++) map.Step(Time.fixedDeltaTime);
                Check(enemy.Body.Position == position, "Disabled AI moved its character body");
                ui.Settings.debugPanel = false;
                Check(!HplDebugSession.EnemiesPaused, "Disabling panel must release AI override");
                string path = HplSaveHandler.AutoSave(map);
                Check(File.Exists(path) && HplSaveHandler.ReadFile(path) != null, "Debug session save must be readable");
                HplGame.Reset();
                Check(!HplDebugSession.Active && !HplDebugSession.DisableEnemyAI && HplGame.Items.Count == 0, "New game / load must reset debug run");
                CheckArchives(Stage("03_archives"), Check);
                File.WriteAllText(report, $"PASS: {checks} debug panel checks, {stages.Count} entry presets\n");
                Debug.Log(File.ReadAllText(report));
            }
            catch (Exception ex)
            {
                File.WriteAllText(report, $"FAIL after {checks} checks: {ex}\n");
                Debug.LogException(ex);
                if (Application.isBatchMode) EditorApplication.Exit(1);
                throw;
            }
            finally
            {
                HplGame.Reset();
                AudioListener.volume = volume;
                Physics.simulationMode = physics;
                Time.timeScale = timeScale;
                Cursor.lockState = cursor; Cursor.visible = visible;
            }
        }

        public static void CheckPlanBatch() => CheckPlans(false);
        public static void CheckAllPlansBatch() => CheckPlans(true);

        static void CheckPlans(bool all)
        {
            var mode = Physics.simulationMode;
            float volume = AudioListener.volume;
            var folder = HplSaveHandler.FolderOverride;
            try
            {
                AudioListener.volume = 0;
                HplSaveHandler.FolderOverride = Path.GetFullPath("Logs/LevelPlan/Saves");
                Physics.simulationMode = SimulationMode.Script;
                var stages = HplDebugProgression.AvailableStages().GroupBy(e => e.ScenePath).Select(g => g.First()).ToList();
                if (all)
                    foreach (var stage in stages) CheckPlan(stage);
                else CheckPlan(stages.Single(e => e.MapName == "18_cistern"));
            }
            finally
            {
                HplGame.Reset();
                HplSaveHandler.FolderOverride = folder;
                Physics.simulationMode = mode;
                AudioListener.volume = volume;
            }
        }

        static void CheckPlan(HplDebugProgression.Stage entry)
        {
            HplGame.Reset();
            HplDebugSession.Start(entry, false);
            EditorSceneManager.OpenScene(entry.ScenePath);
            var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
            Invoke(player, "Awake"); Invoke(player, "Start");
            player.readDevices = false;
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.disableAutoSaves = true;
            map.Build(); map.Begin();
            for (int i = 0; i < 30; i++) map.Step(Time.fixedDeltaTime);
            var world = new HplDebugWorld(map);
            var points = world.Points();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var plan = new HplDebugPlan(map, points);
            Debug.Log($"[Plan] {timer.ElapsedMilliseconds} ms, floors {string.Join(", ", plan.Levels)}, player {player.Body.FeetPosition}");
            if ((map.MapName == "18_cistern" && plan.Levels.Count < 2) || plan.Floor != plan.Nearest(player.Body.FeetPosition.y))
                throw new InvalidOperationException("Missing player floor");
            try
            {
                for (int i = 0; i < plan.Levels.Count; i++)
                {
                    plan.Floor = i;
                    var image = plan.Image();
                    int filled = image.GetPixels32().Count(pixel => pixel.a > 0);
                    Debug.Log($"[Plan] {image.width}x{image.height} at {plan.Levels[i]} m, {filled} floor pixels");
                    if (filled < 50 || filled == image.width * image.height) throw new InvalidOperationException("Empty or solid floor");
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(plan.Image()); }
            if (map.MapName == "18_cistern" && plan.Markers.Count(m => m.Point.Entity is Props.PropWheel && m.Floor == plan.Nearest(2.5f)) != 4)
                throw new InvalidOperationException("Missing valves on the walkway");
            foreach (var m in plan.Markers)
            {
                Debug.Log($"[Plan] {m.Point.Name} {m.Position} floor {plan.Levels[m.Floor]} kind {m.Kind}");
                plan.Floor = m.Floor;
                if (!plan.Visible(m)) throw new InvalidOperationException("Missing marker");
                plan.SetFilter(m.Kind, false);
                if (plan.Visible(m)) throw new InvalidOperationException("Filter ignored");
                plan.SetFilter(m.Kind, true);
                plan.Floor = (m.Floor + 1) % plan.Levels.Count;
                if (plan.Levels.Count > 1 && plan.Visible(m)) throw new InvalidOperationException("Marker on wrong floor");
            }
            int items = map.Entities.Count(e => e is Props.PropItem && e.Active && !map.IsDestroyPending(e));
            if (plan.Markers.Count(m => m.Kind < 3) != items) throw new InvalidOperationException("Item count mismatch");
            var start = player.Body.FeetPosition;
            foreach (var m in plan.Markers)
            {
                plan.Floor = m.Floor;
                if (!world.Teleport(m.Point, out string message, plan)) throw new InvalidOperationException(message);
                Debug.Log($"[Plan] {message} {player.Body.FeetPosition}");
                if (!plan.OnFloor(player.Body.FeetPosition.y) || Vector3.Distance(player.Body.FeetPosition, m.Position) > 5 ||
                    !world.Return() || Vector3.Distance(start, player.Body.FeetPosition) > .1f)
                    throw new InvalidOperationException($"Teleport or return failed: {map.MapName} {m.Point.Name}");
            }
            Debug.Log($"[Plan] PASS {map.MapName} floors={plan.Levels.Count} markers={plan.Markers.Count} items={items}");
        }

        /// <summary>Points, items, snapshots and progress steps on the real 03_archives.</summary>
        static void CheckArchives(HplDebugProgression.Stage entry, Action<bool, string> check)
        {
            HplGame.Reset();
            HplDebugSession.Start(entry, false);
            EditorSceneManager.OpenScene(entry.ScenePath);
            var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
            Invoke(player, "Awake"); Invoke(player, "Start");
            player.readDevices = false;
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.Build();
            var world = new HplDebugWorld(map);
            map.Begin();
            for (int i = 0; i < 30; i++) map.Step(Time.fixedDeltaTime);

            var points = world.Points();
            foreach (var category in HplDebugWorld.Categories.Skip(1))
                Debug.Log($"[DebugPanelCheck] {category}: {points.Count(p => p.Category == category)}");
            foreach (var category in new[] { "Записки", "Предметы", "Двери", "Механизмы", "Мебель", "Входы" })
                check(points.Any(p => p.Category == category), "No points: " + category);
            foreach (var group in HplDebugWorld.Groups)
            {
                var members = points.Where(p => p.Group == group).ToList();
                check(members.Count > 0, "Empty group: " + group);
                Debug.Log($"[DebugPanelCheck] short list {group}: " + string.Join(" | ", members.Select(p => p.Label)));
            }
            check(points.Single(p => p.Name == "key_study_1").Group == "Предметы" && points.Single(p => p.Name == "tinderbox_1").Group == null &&
                  points.Single(p => p.Name == "mansion_1").Group == "Двери", "Short list content");
            check(points.Any(p => p.Group == "Столы" && p.Label.Contains(points.Single(i => i.Name == "key_study_1").Title)),
                  "No table with the key on it");
            int failed = 0, hidden = 0, tried = 0;
            foreach (var point in points.Where(p => p.Category is "Записки" or "Предметы" or "Двери" or "Механизмы" or "Мебель"))
            {
                tried++;
                if (!world.Teleport(point, out string message)) { failed++; Debug.Log("[DebugPanelCheck] " + message); continue; }
                if (message.Contains("преградой")) { hidden++; Debug.Log("[DebugPanelCheck] " + message); }
                float distance = Vector3.Distance(player.Body.FeetPosition, HplDebugWorld.Bounds(point).center);
                if (distance >= 7f) Debug.Log($"[DebugPanelCheck] far: {point.Name} {distance:0.0} m");
            }
            Debug.Log($"[DebugPanelCheck] teleports: {tried}, no spot {failed}, hidden {hidden}");
            check(failed * 20 <= tried, $"Too many points without a free spot: {failed} of {tried}");
            foreach (var name in new[] { "diary_paper01_2", "note_paper01_3", "key_study_1", "mansion_1", "SecretBook_1" })
            {
                var point = world.Points().Single(p => p.Name == name);
                check(world.Teleport(point, out string message), "No spot: " + name);
                float distance = Vector3.Distance(player.Body.FeetPosition, HplDebugWorld.Bounds(point).center);
                Debug.Log($"[DebugPanelCheck] {message}: {distance:0.00} m");
                check(distance < 4f, "Too far from " + name);
            }
            check(world.CanReturn && world.Return(), "Return failed");

            var key = world.Items.Single(i => i.Name == "key_study_1");
            check(world.Give(key) && HplGame.GetItem("key_study_1") != null && world.Prop("key_study_1") != null, "Silent give keeps the prop");
            check(!HplGame.GlobalVars.ContainsKey("key_study_1"), "Silent give ran the pickup callback");
            check(!world.Give(key), "Silent give duplicated");
            world.Remove(HplGame.GetItem("key_study_1"), true);
            check(HplGame.GetItem("key_study_1") == null, "Item not removed");
            player.Lantern.SetActive(true, false);
            world.Remove(HplGame.Items.First(i => i.type == "Lantern"), true);
            check(!player.lanternActive, "Lantern stayed lit without the item");
            int tinder = player.tinderboxes;
            check(world.PickUp(world.Prop("tinderbox_1")) && player.tinderboxes == tinder + 1 && world.Prop("tinderbox_1") == null, "Real pickup");
            check(world.Items.Any(i => i.Name == "tinderbox_1"), "Picked up item left the level list");

            string folder = Path.GetFullPath("Logs/DebugSnapshotCheck");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            HplDebugSnapshots.FolderOverride = folder;
            try
            {
                check(HplDebugSnapshots.Create(map, "до этапов: тест") != null && HplDebugSnapshots.Create(map, "до этапов: тест") != null, "Snapshot not written");
                var list = HplDebugSnapshots.List();
                check(list.Count == 2 && list.All(e => e.Map == "03_archives") && HplSaveHandler.ReadFile(list[0].File) != null, "Snapshot list");
                HplDebugSnapshots.Delete(list[0]);
                check(HplDebugSnapshots.List().Count == 1, "Snapshot delete");
            }
            finally
            {
                HplDebugSnapshots.FolderOverride = null;
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }

            var steps = HplDebugStages.ForMap("03_archives");
            check(steps.All(s => !s.Done(map)), "Fresh map has finished steps");
            Vector3 shelfBefore = map.GetEntityByName("shelf_secret_door_1").AttachTransform.position;
            HplDebugStages.Run(world, map, steps.Count - 1, true);
            for (int i = 0; i < 60 * 20; i++) map.Step(Time.fixedDeltaTime);
            for (int i = 0; i < steps.Count; i++) check(steps[i].Done(map), "Step not done: " + steps[i].Title);
            check(HplGame.JournalEntries.Count(e => e.type == "Diary") == 3 && !map.GetEntityByName("orb_1").Active, "Diary step");
            check(HplGame.GetQuest("03Books") is { active: false }, "Books quest");
            check(HplGame.GetItem("key_study_1") != null && map.GetEntityByName("mansion_8").Active && !map.GetEntityByName("mansion_1").Active, "Key step");
            check(map.GetEntityByName("mansion_2") is RTXMnesia.Props.PropSwingDoor { Locked: true }, "Cave in step");
            float moved = Vector3.Distance(shelfBefore, map.GetEntityByName("shelf_secret_door_1").AttachTransform.position);
            Debug.Log($"[DebugPanelCheck] shelf moved {moved:0.00} m");
            check(moved > 0.5f, "Shelf did not open");
            world.SetLocked(map.GetEntityByName("mansion_2"), false);
            check(map.GetEntityByName("mansion_2") is RTXMnesia.Props.PropSwingDoor { Locked: false }, "Unlock");
        }

        static void Invoke(object target, string method) => target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)?.Invoke(target, null);
    }
}
