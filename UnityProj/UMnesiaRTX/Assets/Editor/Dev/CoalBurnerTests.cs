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
    /// Diagnostics for the coal puzzle of 13_machine_room: check the coal colliders and callbacks, then throw
    /// three pieces through the open hatch using the player's grab and attack actions. Batch:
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
            float volume = AudioListener.volume;
            AudioListener.volume = 0f;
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

                // Stage each piece within reach outside the hatch. The player's throw supplies the only launch impulse.
                Vector3 center = area.GameObject.transform.position;
                var hatch = (PropSwingDoor)map.GetEntityByName("elevator_machine_hatch_1");
                hatch.SetClosed(false, false);
                var hinge = hatch.Joints[0];
                var hatchBody = hinge.Child;
                Vector3 pivot = hinge.PivotPoint;
                var opening = Quaternion.AngleAxis((hinge.MaxAngle - hinge.GetAngle()) * Mathf.Rad2Deg, hinge.PinDir);
                hatchBody.SetPose(pivot + opening * (hatchBody.Position - pivot), opening * hatchBody.Rotation);
                player.PlaceAt(new Vector3(center.x + 1.65f, -7.995f, center.z), -Mathf.PI / 2f);
                player.Crouch(true);
                Step(map, 0.5f);
                if (hatch.GetDoorState() != 1)
                    throw new System.InvalidOperationException("The hatch did not stay open");
                for (int i = 1; i <= 3; i++)
                {
                    string name = $"coal_{i}";
                    var coal = map.GetEntityByName(name) as HplProp;
                    if (coal == null) throw new System.InvalidOperationException($"{name}: missing");
                    if (!coal.CollideCallbacks.Any) throw new System.InvalidOperationException($"{name}: no collide callbacks registered");
                    var body = coal.MainBody;
                    if (body == null) throw new System.InvalidOperationException($"{name}: no main body");
                    body.SetPose(player.LogicCameraPosition + new Vector3(-0.65f, -0.07f, 0f), body.Rotation);
                    body.LinearVelocity = Vector3.zero;
                    body.AngularVelocity = Vector3.zero;
                    Physics.SyncTransforms();
                    Aim(player, body.WorldCenterOfMass);
                    Step(map, Time.fixedDeltaTime);
                    player.DoAction(PlayerAction.Interact, true);
                    if (player.States.CurrentType != PlayerStateType.InteractGrab)
                        throw new System.InvalidOperationException($"{name}: player did not grab the coal");

                    Aim(player, center + Vector3.up * 0.94f);
                    Step(map, 0.15f);
                    if (HplCollision.CheckEntityCollision(coal, area) || LocalVar(map, "CoalOK") != i - 1)
                        throw new System.InvalidOperationException($"{name}: already counted before the throw");
                    log.Info($"{name}: throwing from {body.Position:F3}, aim {player.LogicCameraRotation * Vector3.forward:F3}");
                    player.DoAction(PlayerAction.Attack, true);
                    player.DoAction(PlayerAction.Attack, false);
                    player.DoAction(PlayerAction.Interact, false);
                    Step(map, 1.5f);
                    int count = LocalVar(map, "CoalOK");
                    log.Info($"{name}: landed at {body.Position:F3}, CoalOK = {count}");
                    if (count != i || !coal.InteractionDisabled)
                        throw new System.InvalidOperationException($"{name}: not counted after the throw (CoalOK = {count}, expected {i})");
                }
                log.Info("PASS: three player throws into the burner give CoalOK = 3");
            }
            catch (System.Exception ex)
            {
                log.Error($"FAIL: {ex.Message}\n{ex.StackTrace}");
                throw;
            }
            finally
            {
                Physics.simulationMode = simulationMode;
                HplGame.Reset();
                AudioListener.volume = volume;
                log.Save("Coal burner diagnostics");
            }
        }

        static void Aim(AmnesiaPlayer player, Vector3 target)
        {
            Vector3 direction = target - player.LogicCameraPosition;
            float yaw = Mathf.Atan2(direction.x, direction.z);
            float pitch = -Mathf.Atan2(direction.y, new Vector2(direction.x, direction.z).magnitude);
            player.AddLook(Mathf.DeltaAngle(player.Yaw * Mathf.Rad2Deg, yaw * Mathf.Rad2Deg) * Mathf.Deg2Rad,
                           pitch - player.Pitch);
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
            map.disableAutoSaves = true;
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
