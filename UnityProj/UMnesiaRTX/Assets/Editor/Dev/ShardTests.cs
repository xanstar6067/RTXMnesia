using System;
using System.Linq;
using RTXMnesia.Player;
using RTXMnesia.Props;
using RTXMnesia.Save;
using RTXMnesia.ScriptApi;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    public static class ShardTests
    {
        // Batch only. Use the actual imported break templates on a flat floor above the level.
        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                Sweep("10_daniels_room", "mansion_1", "wine01", "vase01", "vase02", "ink_bottle", "mansion");
                Sweep("04_wine_cellar_lab", "barrel01_17", "wood_box01", "wood_box02", "wood_box03", "barrel01");
            }
            finally { Physics.simulationMode = mode; }
        }

        // Compare the same scene with and without 100 scattered sets of box fragments.
        public static void RunStress()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                var map = Open("04_wine_cellar_lab");
                var floor = new GameObject("Floor").AddComponent<BoxCollider>();
                floor.size = new Vector3(50, 1, 50);
                floor.transform.position = new Vector3(0, 99.5f, 0);
                Physics.SyncTransforms();
                var props = new System.Collections.Generic.List<PropObject>();
                float dt = Time.fixedDeltaTime;
                double Measure(int steps)
                {
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    for (int i = 0; i < steps; i++)
                    {
                        foreach (var prop in props) prop.UpdateLogic(dt);
                        map.PhysicsWorld.Step(dt);
                    }
                    return timer.Elapsed.TotalMilliseconds / steps;
                }
                double Median() => Enumerable.Range(0, 5).Select(_ => Measure(60)).OrderBy(t => t).ElementAt(2);
                Measure(480);
                double baseline = Median();
                for (int i = 0; i < 100; i++)
                    props.Add((PropObject)map.CreateEntity("stress_" + i, "wood_box01_broken.ent",
                        new Vector3(4 * (i % 10) - 18, 102, 4 * (i / 10) - 18), Quaternion.identity, Vector3.one));
                Physics.SyncTransforms();
                double falling = Measure(60);
                Measure(420);
                double settled = Median();
                var bodies = props.SelectMany(p => p.PhysicsBodies).ToArray();
                Debug.Log($"Debris stress: {bodies.Count(b => b.Rigidbody.IsSleeping())}/{bodies.Length} sleeping, " +
                    $"ms/step baseline {baseline:F3}, first second {falling:F3}, settled {settled:F3}");
            }
            finally { Physics.simulationMode = mode; }
        }

        static HplMap Open(string scene, bool initPlayer = false)
        {
            EditorSceneManager.OpenScene($"Assets/AmnesiaImported/Levels/maps/main/ch01/{scene}.unity");
            if (initPlayer)
            {
                var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
                player.readDevices = false;
                Physics.SyncTransforms();
                const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic;
                typeof(AmnesiaPlayer).GetMethod("Awake", flags).Invoke(player, null);
                typeof(AmnesiaPlayer).GetMethod("Start", flags).Invoke(player, null);
            }
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.runScript = false;
            map.Build();
            return map;
        }

        static void Grab(HplMap map, PropObject prop, float dt)
        {
            var player = map.player;
            var target = prop.PhysicsBodies.SelectMany(b => b.Colliders)
                .OrderByDescending(c => c.bounds.max.y).First().bounds.center;
            player.PlaceAt(new Vector3(target.x, 100, target.z - 0.8f), 0);
            var delta = target - player.LogicCameraPosition;
            player.AddPitch(Mathf.Atan2(delta.y, delta.z) * 0.5f);
            player.States.Current.Update(dt);
            var body = player.BodyInFocus;
            if (player.EntityInFocus != prop || body == null || !body.Rigidbody.IsSleeping())
                throw new Exception("No sleeping fragment in focus: " + prop.Name);
            float mass = body.Mass, y = body.Position.y;
            player.States.Current.OnDoAction(PlayerAction.Interact, true);
            if (player.States.CurrentType != PlayerStateType.InteractGrab || PlayerStateVars.InteractBody != body ||
                prop.PhysicsBodies.Any(b => b != body && !b.Gravity))
                throw new Exception("Wrong fragment grabbed: " + prop.Name);
            for (int i = 0; i < 40; ++i)
            {
                player.AddPitch(0.01f);
                player.States.Current.PostUpdate(dt);
                map.PhysicsWorld.Step(dt);
            }
            if (body.Position.y < y + 0.15f || player.States.CurrentType != PlayerStateType.InteractGrab)
                throw new Exception("Could not lift: " + prop.Name);
            player.States.Current.OnDoAction(PlayerAction.Interact, false);
            if (!body.Gravity || !Mathf.Approximately(body.Mass, mass)) throw new Exception("Release: " + prop.Name);
            Debug.Log("Shard grab passed: " + prop.Name);
        }

        static void Sweep(string scene, string source, params string[] names)
        {
            var map = Open(scene, true);
            var floor = new GameObject("Floor").AddComponent<BoxCollider>();
            floor.size = new Vector3(20, 1, 6);
            floor.transform.position = new Vector3(0, 99.5f, 0);
            var box = new GameObject("Pusher").AddComponent<Rigidbody>();
            box.isKinematic = true;
            box.gameObject.AddComponent<BoxCollider>().size = new Vector3(18, 1, 0.5f);
            box.position = new Vector3(0, 100.5f, -2);
            var props = names.Select((name, i) => (PropObject)map.CreateEntity("test_" + name,
                name + "_broken.ent", new Vector3(3 * i - 6, 100.5f, 0), Quaternion.identity, Vector3.one)
                ?? throw new Exception("Missing template: " + name)).ToArray();
            Physics.SyncTransforms();
            float dt = Time.fixedDeltaTime;
            for (float t = 0; t < 8; t += dt)
            {
                foreach (var prop in props)
                    if (!map.IsDestroyPending(prop)) prop.UpdateLogic(dt);
                map.PhysicsWorld.Step(dt);
            }
            foreach (var prop in props)
                if (map.IsDestroyPending(prop)) throw new Exception("Debris expired: " + prop.Name);
            map.DestroyPendingEntitiesNow();
            foreach (var prop in props) Grab(map, prop, dt);
            for (float t = 0; t < 8; t += dt) map.PhysicsWorld.Step(dt);
            var start = props.SelectMany(p => p.PhysicsBodies).ToDictionary(b => b, b => b.Position);
            Debug.Log($"Debris asleep before sweep: {start.Keys.Count(b => b.Rigidbody.IsSleeping())}/{start.Count}");
            for (float t = 0; t < 4; t += dt)
            {
                box.MovePosition(box.position + Vector3.forward * dt);
                map.PhysicsWorld.Step(dt);
            }
            foreach (var prop in props)
            {
                if (!map.Entities.Contains(prop) || !prop.PhysicsBodies.Any(b =>
                    b.Position.z - start[b].z > 1 && b.Position.y >= 99.9f))
                    throw new Exception("Missing or immovable shards: " + prop.Name);
                Debug.Log($"Shard sweep passed: {prop.Name}, {prop.PhysicsBodies.Count} bodies");
            }

            var original = (HplProp)map.GetEntityByName(source);
            original.SetHealth(0);
            map.DestroyPendingEntitiesNow();
            var debris = (PropObject)map.GetEntityByName(source + "_broken");
            if (debris == null) throw new Exception("Did not break " + source);
            var bodies = props.Append(debris).ToDictionary(p => p.Name,
                p => p.PhysicsBodies.Select(b => new Pose(b.Position, b.Rotation)).ToArray());
            var json = JsonUtility.ToJson(HplSavedMaps.CaptureCurrent(map));
            map = Open(scene);
            HplSavedMaps.Apply(map, JsonUtility.FromJson<SavedMap>(json));
            Check("save");
            HplSavedMaps.SaveMap(map);
            map = Open(scene);
            HplSavedMaps.LoadMap(map);
            Check("revisit");
            HplSavedMaps.Reset();

            void Check(string mode)
            {
                var restored = map.GetEntityByName(source);
                if (restored != null && (restored is not PropSwingDoor door || !door.IsBroken ||
                    door.PhysicsBodies.Any(b => !b.IsStatic && b.Active)))
                    throw new Exception($"Intact {source} after {mode}");
                foreach (var pair in bodies)
                {
                    var prop = map.Entities.OfType<PropObject>().Single(p => p.Name == pair.Key);
                    if (prop.PhysicsBodies.Any(b => !b.IsStatic && !prop.CanInteract(b)))
                        throw new Exception($"Cannot grab {pair.Key} after {mode}");
                    if (prop.PhysicsBodies.Count != pair.Value.Length) throw new Exception(pair.Key);
                    for (int i = 0; i < pair.Value.Length; ++i)
                    {
                        var body = prop.PhysicsBodies[i];
                        var pose = pair.Value[i];
                        if (Vector3.Distance(body.Position, pose.position) > 0.001f ||
                            Quaternion.Angle(body.Rotation, pose.rotation) > 0.1f)
                            throw new Exception($"Moved {pair.Key}/{i} after {mode}");
                    }
                }
                Debug.Log($"Debris {mode} passed: {scene}, {bodies.Values.Sum(v => v.Length)} bodies");
            }
        }
    }
}
