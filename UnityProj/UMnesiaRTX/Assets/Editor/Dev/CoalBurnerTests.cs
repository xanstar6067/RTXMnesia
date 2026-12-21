using System.Reflection;
using RTXMnesia.Hpl;
using RTXMnesia.Importer;
using RTXMnesia.Player;
using RTXMnesia.Props;
using RTXMnesia.ScriptApi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    /// <summary>
    /// Diagnostics for the coal puzzle of 13_machine_room: are the collide callbacks of coal_1..12 registered,
    /// do the props have bodies and colliders, does HplCollision.CheckEntityCollision see the overlap with the
    /// AreaBurner trigger and does CoalOK grow after the steps. Batch:
    /// -batchmode -nographics -quit -projectPath ... -executeMethod RTXMnesia.EditorDev.CoalBurnerTests.RunBatch
    /// Result in Logs/AmnesiaImport.log.
    /// </summary>
    public static class CoalBurnerTests
    {
        [MenuItem("Tools/RTXMnesia/Tests/Coal burner diagnostics")]
        public static void RunBatch()
        {
            var log = new ImportLog();
            var simulationMode = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            try
            {
                HplGame.Reset();
                var (map, player) = Open("maps/main/ch01/13_machine_room.map");
                log.Info($"script: {map.Script?.GetType().FullName ?? "null"}, entities: {map.Entities.Count}");

                var area = map.GetEntityByName("AreaBurner");
                log.Info($"AreaBurner: {(area == null ? "MISSING" : area.GetType().Name + ", active=" + area.Active)}");
                LogColliders(log, "AreaBurner", area);

                foreach (string name in new[] { "coal_1", "coal_2", "coal_3", "coal_10" })
                {
                    var coal = map.GetEntityByName(name);
                    log.Info($"{name}: {(coal == null ? "MISSING" : coal.GetType().Name + ", active=" + coal.Active + ", bodies=" + coal.BodyCount + ", collideCallbacks=" + coal.CollideCallbacks.Any)}");
                    LogColliders(log, name, coal);
                    log.Info($"{name}: direct CheckEntityCollision vs AreaBurner = {HplCollision.CheckEntityCollision(coal, area)}");
                }

                // The puzzle itself: three coal chunks posed inside the trigger, then steps.
                foreach (string name in new[] { "coal_1", "coal_2", "coal_3" })
                {
                    var coal = map.GetEntityByName(name) as HplProp;
                    if (coal == null) throw new System.InvalidOperationException($"{name}: missing");
                    if (!coal.CollideCallbacks.Any) throw new System.InvalidOperationException($"{name}: no collide callbacks registered");
                    var body = coal.MainBody;
                    if (body == null) throw new System.InvalidOperationException($"{name}: no main body");
                    body.SetPose(area.GameObject.transform.position, body.Rotation);
                    Physics.SyncTransforms();
                    if (!HplCollision.CheckEntityCollision(coal, area))
                        throw new System.InvalidOperationException($"{name} posed in AreaBurner: the collision is not seen");
                    Step(map, 0.2f);
                    log.Info($"{name}: CoalOK = {LocalVar(map, "CoalOK")}");
                }
                Step(map, 1f);
                if (LocalVar(map, "CoalOK") != 3) throw new System.InvalidOperationException($"CoalOK = {LocalVar(map, "CoalOK")}, expected 3");
                log.Info($"PASS: three coal chunks in AreaBurner give CoalOK = 3");
            }
            catch (System.Exception ex)
            {
                log.Error($"FAIL: {ex.Message}\n{ex.StackTrace}");
                Debug.LogError($"FAIL: {ex.Message}");
            }
            finally
            {
                Physics.simulationMode = simulationMode;
                HplGame.Reset();
                log.Save("Coal burner diagnostics");
            }
        }

        static void LogColliders(ImportLog log, string what, HplEntity entity)
        {
            if (entity == null) return;
            for (int b = 0; b < entity.BodyCount; b++)
            {
                var colliders = entity.GetBodyColliders(b);
                log.Info($"  {what} body {b}: {colliders?.Count ?? 0} colliders");
                if (colliders == null) continue;
                foreach (var c in colliders)
                    log.Info($"    {c.name}: type={c.GetType().Name}, enabled={c.enabled}, activeInHierarchy={c.gameObject.activeInHierarchy}, layer={c.gameObject.layer}, trigger={c.isTrigger}");
            }
        }

        static int LocalVar(HplMap map, string name)
        {
            var method = typeof(HplScript).GetMethod("GetLocalVarInt", BindingFlags.Instance | BindingFlags.NonPublic);
            return method == null ? -1 : (int)method.Invoke(map.Script, new object[] { name });
        }

        static (HplMap map, AmnesiaPlayer player) Open(string mapFile)
        {
            string scenePath = LevelConverter.ScenePathFor(System.IO.Path.Combine(AmnesiaPaths.SourceRoot, mapFile));
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            HplMath.Seed(1);
            var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
            Physics.SyncTransforms();
            player.readDevices = false;
            player.GetType().GetMethod("Awake", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(player, null);
            player.GetType().GetMethod("Start", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(player, null);
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.Build();
            map.Begin();
            return (map, player);
        }

        static void Step(HplMap map, float seconds)
        {
            int steps = Mathf.Max(1, Mathf.RoundToInt(seconds / Time.fixedDeltaTime));
            for (int i = 0; i < steps; i++) map.Step(Time.fixedDeltaTime);
        }
    }
}