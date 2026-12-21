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
        public static void DanielsRoom()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                CheckDanielsRoom(null);
                string path = Environment.GetEnvironmentVariable("RTXMNESIA_DRAWER_SAVE");
                if (!string.IsNullOrEmpty(path))
                    CheckDanielsRoom(JsonUtility.FromJson<SaveGame>(System.IO.File.ReadAllText(path)).map);
            }
            finally { Physics.simulationMode = mode; }
        }

        static void CheckDanielsRoom(SavedMap save)
        {
            var map = Open("10_daniels_room", true);
            if (save != null) HplSavedMaps.Apply(map, save);
            Physics.SyncTransforms();
            if (save == null)
            {
                CheckPage(new(-10.222f, 1.763f, 13.542f), new(0.296f, -0.726f, 0.621f), "diary_paper01_2");
                CheckPage(new(-22.085f, 1.754f, 13.904f), new(-0.061f, -0.88f, 0.471f), "diary_paper01_1");
            }
            foreach (var item in map.Entities.OfType<PropItem>())
                if (item.ShowPickupGlow == (item.ItemType is "Note" or "Diary"))
                    throw new Exception("Wrong pickup glow " + item.Name);
            var chest = (PropObject)map.GetEntityByName("chest_of_drawers_nice_broken_1");
            var drawers = chest.PhysicsBodies.Where(b => b.Data.hplId is 32 or 34).ToArray();
            if (drawers.Length != 2 || drawers.Any(b => b.Colliders.Length != 5 || !b.Collide)) throw new Exception("Missing loose drawers");
            if (save == null)
            {
                var simple = (PropObject)map.GetEntityByName("chest_of_drawers_simple_broken_1");
                var loose = simple.PhysicsBodies.Where(b => b.Data.hplId is 30 or 31 or 32).ToArray();
                if (loose.Length != 3 || loose.Any(b => b.Colliders.Length != 5 || !b.Collide))
                    throw new Exception("Missing simple drawer panels");
                drawers = drawers.Concat(loose).ToArray();
            }
            for (int step = 0; step <= 300; step++)
            {
                if (step > 0) map.PhysicsWorld.Step(Time.fixedDeltaTime);
                if (step != 0 && step != 300) continue;
                Physics.SyncTransforms();
                foreach (var b in drawers)
                {
                    var hit = PropPlacementAudit.Deepest(b);
                    Debug.Log($"DRAWER {step} {b.Data.hplId} {b.HplPosition} {hit} sleeping={b.Rigidbody.IsSleeping()}");
                    if (hit.mm > 5f || (step == 300 && !b.Rigidbody.IsSleeping()))
                        throw new Exception("Drawer overlap or unstable pose");
                }
            }
        }

        static void CheckPage(Vector3 camera, Vector3 direction, string name)
        {
            PlayerStateNormal.GetClosestEntity(camera, direction.normalized, 20f, out float distance,
                out var body, out var entity);
            if (entity is not PropItem item || item.Name != name || item.ShowPickupGlow ||
                distance > item.MaxFocusDistance || !item.CanInteract(body))
                throw new Exception($"Diary focus {name}: {entity?.Name} at {distance}");
        }

        public static void Study()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                CheckStudy();
            }
            finally { Physics.simulationMode = mode; }
        }

        static void CheckStudy()
        {
            var map = Open("11_study", true);
            var world = map.PhysicsWorld;
            var shovel = world.Bodies.First(b => b.Name == "shovel_1_Body_1");
            var chair = (PropObject)map.GetEntityByName("chair_nice02_2");
            var ink = (PropObject)map.CreateEntity("study_ink", "ink_bottle_broken.ent",
                new Vector3(0, 100, 0), Quaternion.identity, Vector3.one);
            var feather = ink.PhysicsBodies.First(b => b.Data.name == "Body_2");
            Physics.SyncTransforms();
            float dt = Time.fixedDeltaTime;
            if (PropPlacementAudit.Deepest(shovel).mm > 1f)
                throw new Exception("Shovel starts inside the table");
            for (int i = 0; i < 300; i++) world.Step(dt);
            if (!shovel.Rigidbody.IsSleeping() || shovel.Position.y < 1f)
                throw new Exception("Shovel did not settle on the table");

            // Move the held quill, then stop. Its free flight limits used to drive the grab PID
            // into a sustained oscillation even without contacts or further camera input.
            var player = map.player;
            player.PlaceAt(new Vector3(0, 100, 0), 0);
            feather.SetPose(player.LogicCameraPosition + Vector3.forward, Quaternion.identity);
            ink.OnInteract(feather, feather.HplPosition);
            for (int i = 0; i < 90; i++)
            {
                if (i < 30) player.AddPitch(0.02f);
                player.States.Current.PostUpdate(dt);
                world.Step(dt);
                if (!feather.Grabbed || feather.Gravity || feather.AngularVelocity.magnitude > 10f)
                    throw new Exception("Unstable quill grip at step " + i);
            }
            if (feather.LinearVelocity.magnitude > 0.01f || feather.AngularVelocity.magnitude > 0.05f)
                throw new Exception("Quill still moving after camera stopped");
            player.States.Current.OnDoAction(PlayerAction.Interact, false);
            world.Step(dt);
            if (feather.Grabbed || !feather.Gravity || feather.LinearVelocity.y >= 0f)
                throw new Exception("Quill did not resume falling");

            // Isolate launch speed from wall contacts and gravity using the real chair template.
            player.PlaceAt(new Vector3(5, 100, 0), 0);
            var body = chair.PhysicsBodies.Single();
            body.SetPose(player.LogicCameraPosition + Vector3.forward, Quaternion.identity);
            chair.OnInteract(body, body.HplPosition);
            player.States.Current.OnDoAction(PlayerAction.Attack, true);
            world.Step(dt);
            float speed = Vector3.Dot(body.HplLinearVelocity, player.HplCameraForward);
            if (body.Grabbed || !body.Gravity || Mathf.Abs(speed - chair.GetGrabData().grabThrowImpulse) > 0.1f)
                throw new Exception("Unexpected chair launch speed " + speed);
            Debug.Log($"STUDY PASS: shovel settled, quill held and released, chair thrown at {speed:F2} m/s");
        }

        // Batch only. Use the actual imported break templates on a flat floor above the level.
        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                CheckShardImpacts();
                CheckPieces();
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

        // A glass shard dropped from 3 m must create the glass impact sound (the originals muted debris).
        static void CheckShardImpacts()
        {
            var map = Open("10_daniels_room", true);
            var floor = new GameObject("Floor").AddComponent<BoxCollider>();
            floor.size = new Vector3(20, 1, 6);
            floor.transform.position = new Vector3(0, 99.5f, 0);
            Physics.SyncTransforms();
            float dt = Time.fixedDeltaTime;
            // Let the room settle: the original limit of 6 impacts per 0.4 s is global, and settling
            // furniture would otherwise spend the whole budget before the shard lands.
            for (int i = 0; i < 300; i++) map.PhysicsWorld.Step(dt);
            var prop = (PropObject)map.CreateEntity("impact_wine", "wine01_broken.ent",
                new Vector3(0, 103, 0), Quaternion.identity, Vector3.one);
            Physics.SyncTransforms();
            for (int i = 0; i < 240; i++) map.PhysicsWorld.Step(dt);
            if (!map.sound.SoundEntities.Any(s => s.Name == "Impact" &&
                s.Data.name.StartsWith("impact_glass") && s.Position.y > 99f))
                throw new Exception("Falling glass shards made no impact sound");
            Debug.Log("Shard impact sounds passed: " + string.Join(", ",
                map.sound.SoundEntities.Where(s => s.Name == "Impact" && s.Position.y > 99f)
                    .Select(s => s.Data.name).Distinct()));
        }

        // Placed decorative pieces (barrel, wine bottles) are grabbable and sounding too.
        static void CheckPieces()
        {
            var map = Open("05_wine_cellar");
            var pieces = map.Entities.OfType<PropObject>().Where(p =>
                p.Component.file != null &&
                p.Component.file.EndsWith("_pieces.ent", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (pieces.Length == 0) throw new Exception("No placed pieces on 05_wine_cellar");
            foreach (var prop in pieces)
            {
                if (prop.ObjType != PropObject.ObjectType.Grab)
                    throw new Exception("Pieces not grabbable: " + prop.Name);
                foreach (var b in prop.PhysicsBodies)
                {
                    if (b.IsStatic) continue;
                    if (!prop.CanInteract(b) || !b.Data.useSurfaceEffects)
                        throw new Exception("Pieces body not grabbable or silent: " + b.Name);
                }
            }
            Debug.Log($"Placed pieces passed: {pieces.Length} entities grabbable and sounding");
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
            // Zero-damping hull shards can keep micro-rocking past the common 8 s settle; wait up to 5 s more.
            for (int i = 0; i < 300 && prop.PhysicsBodies.Any(b => !b.Rigidbody.IsSleeping()); i++)
                map.PhysicsWorld.Step(dt);
            var target = prop.PhysicsBodies.SelectMany(b => b.Colliders)
                .OrderByDescending(c => c.bounds.max.y).First().bounds.center;
            player.PlaceAt(new Vector3(target.x, 100, target.z - 0.8f), 0);
            var delta = target - player.LogicCameraPosition;
            player.AddPitch(Mathf.Atan2(delta.y, delta.z) * 0.5f);
            player.States.Current.Update(dt);
            var body = player.BodyInFocus;
            if (player.EntityInFocus != prop || body == null || !body.Rigidbody.IsSleeping())
            {
                foreach (var b in prop.PhysicsBodies)
                    Debug.Log($"GRAB FAIL {prop.Name} {b.Data.name} y={b.Position.y:F3} sleep={b.Rigidbody.IsSleeping()} " +
                        $"v={b.LinearVelocity.magnitude:F3} w={b.AngularVelocity.magnitude:F3}");
                throw new Exception($"No sleeping fragment in focus: {prop.Name}, focus={player.EntityInFocus?.Name}, body={body?.Name}");
            }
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
            foreach (var prop in props)
                foreach (var b in prop.PhysicsBodies)
                {
                    bool quill = prop.Name == "test_ink_bottle" && b.Data.name is "Body_1" or "Body_2";
                    if (b.Data.useSurfaceEffects == quill)
                        throw new Exception("Wrong surface sounds flag: " + b.Name);
                }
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
