using System;
using System.Linq;
using RTXMnesia.Props;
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
                Sweep("10_daniels_room", "wine01", "vase01", "vase02", "ink_bottle", "mansion");
                Sweep("04_wine_cellar_lab", "wood_box01", "wood_box02", "wood_box03", "barrel01");
            }
            finally { Physics.simulationMode = mode; }
        }

        static void Sweep(string scene, params string[] names)
        {
            EditorSceneManager.OpenScene($"Assets/AmnesiaImported/Levels/maps/main/ch01/{scene}.unity");
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.runScript = false;
            map.Build();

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
            var start = props.SelectMany(p => p.PhysicsBodies).ToDictionary(b => b, b => b.Position);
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
        }
    }
}
