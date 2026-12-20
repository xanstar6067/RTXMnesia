using System;
using System.IO;
using System.Linq;
using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.ScriptApi;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    // Measure authored contacts and contacts that survive settling. No level scripts or scene writes.
    public static class PropPlacementAudit
    {
        // Check the rendered vertices against the support plane, independently of collider contacts.
        public static void DropFunnel()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                HplGame.Reset();
                EditorSceneManager.OpenScene("Assets/AmnesiaImported/Levels/maps/main/ch01/11_study.unity");
                var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                map.runScript = false;
                map.disableEnemyAI = true;
                map.Build();
                Physics.SyncTransforms();
                var world = map.PhysicsWorld;
                var body = world.Bodies.Single(b => b.Name == "funnel_1_Body");
                var rb = body.Rigidbody;
                var mesh = rb.GetComponentInChildren<MeshFilter>();
                var vertices = mesh.sharedMesh.vertices;
                var shelf = map.transform.Find("Entities/shelf_no_back_2/Body_1/Shape_8_box").GetComponent<BoxCollider>();
                var top = shelf.bounds.center + Vector3.up * shelf.bounds.extents.y;
                var floor = top + Vector3.forward;
                if (!Physics.Raycast(floor, Vector3.down, out var hit, 2f, Physics.AllLayers, QueryTriggerInteraction.Ignore)
                    || hit.normal.y < 0.999f || Mathf.Abs(hit.point.y) > 0.05f)
                    throw new InvalidOperationException($"Expected flat floor, got {hit.collider} at {hit.point}");
                int failures = 0;
                foreach (var support in new[] { hit.point, top })
                foreach (float angle in new[] { 0f, 90f, 145f, 180f })
                {
                    rb.position = support + Vector3.up * (support == top ? 0.3f : 1f);
                    rb.rotation = Quaternion.AngleAxis(angle, Vector3.right);
                    rb.linearVelocity = rb.angularVelocity = Vector3.zero;
                    rb.WakeUp();
                    Physics.SyncTransforms();
                    for (int step = 0; step < 420; step++) world.Step(Time.fixedDeltaTime);
                    Physics.SyncTransforms();
                    float gap = (vertices.Min(v => mesh.transform.TransformPoint(v).y) - support.y) * 1000;
                    Debug.Log($"Funnel drop: support {support}, angle {angle}, gap {gap:F2} mm, at {rb.position:F3}, asleep {rb.IsSleeping()}");
                    if (Mathf.Abs(gap) > 5f || !rb.IsSleeping()) failures++;
                }
                if (failures != 0) throw new InvalidOperationException($"{failures} funnel drop failures");
            }
            finally { Physics.simulationMode = mode; }
        }

        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            using var log = new StreamWriter("Logs/PropPlacement.tsv");
            int failures = 0;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                log.WriteLine("map\tbody\tjoints\tstart_mm\tstart_other\tend_mm\tend_other\ttravel_m\tspeed\tspin\tsleep\tposition_hpl\tdirection");
                foreach (string file in Directory.GetFiles("Assets/AmnesiaImported/Levels/maps", "*.unity", SearchOption.AllDirectories)
                             .OrderBy(f => f, StringComparer.Ordinal))
                {
                    HplGame.Reset();
                    var scene = EditorSceneManager.OpenScene(file.Replace('\\', '/'));
                    var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                    map.runScript = false;
                    map.disableEnemyAI = true;
                    map.Build();
                    Physics.SyncTransforms();
                    var world = map.PhysicsWorld;
                    var bodies = world.Bodies.Where(b => b.Active && !b.IsStatic && b.Collide).ToArray();
                    var initial = bodies.Select(b => (b.Position, contact: Deepest(b))).ToArray();
                    var speed = new float[bodies.Length];
                    var spin = new float[bodies.Length];
                    for (int step = 0; step < 300; step++)
                    {
                        world.Step(Time.fixedDeltaTime);
                        if (step < 240) continue;
                        for (int i = 0; i < bodies.Length; i++)
                        {
                            speed[i] = Mathf.Max(speed[i], bodies[i].LinearVelocity.magnitude);
                            spin[i] = Mathf.Max(spin[i], bodies[i].AngularVelocity.magnitude);
                        }
                    }
                    Physics.SyncTransforms();
                    for (int i = 0; i < bodies.Length; i++)
                    {
                        var b = bodies[i];
                        var start = initial[i].contact;
                        var end = Deepest(b);
                        float travel = Vector3.Distance(initial[i].Position, b.Position);
                        bool lost = initial[i].Position.y - b.Position.y > 10f && b.LinearVelocity.y < -10f;
                        bool stuck = end.mm > 10f && (speed[i] > 0.1f || spin[i] > 1f);
                        bool funnel = b.Name == "funnel_1_Body" && (start.mm > 1f || end.mm > 1f || !b.Rigidbody.IsSleeping());
                        if (b.Joints.Count == 0 && (lost || stuck || funnel))
                        {
                            failures++;
                            Debug.LogError($"Placement: {scene.name}/{b.Name}, travel {travel:F2} m, depth {end.mm:F2} mm vs {end.other}, speed {speed[i]:F3}, spin {spin[i]:F3}");
                        }
                        log.WriteLine(FormattableString.Invariant($"{scene.name}\t{b.Name}\t{b.Joints.Count}\t{start.mm:F2}\t{start.other}\t{end.mm:F2}\t{end.other}\t{travel:F3}\t{speed[i]:F3}\t{spin[i]:F3}\t{b.Rigidbody.IsSleeping()}\t{b.HplPosition:F3}\t{start.direction:F3}"));
                    }
                    log.Flush();
                    Debug.Log($"Placement: {scene.name} {bodies.Length} dynamic bodies");
                }
                if (failures != 0) throw new InvalidOperationException($"{failures} placement failures. See Logs/PropPlacement.tsv");
            }
            finally { Physics.simulationMode = mode; }
        }

        static (float mm, string other, Vector3 direction) Deepest(HplPhysicsBody body)
        {
            (float mm, string other, Vector3 direction) best = default;
            foreach (var own in body.Colliders)
            {
                if (!own.enabled || own.isTrigger || !own.gameObject.activeInHierarchy) continue;
                foreach (var other in Physics.OverlapBox(own.bounds.center, own.bounds.extents, Quaternion.identity,
                             Physics.AllLayers, QueryTriggerInteraction.Ignore))
                {
                    if (other.attachedRigidbody == body.Rigidbody || other.gameObject.layer == HplPhysics.CharacterLayer ||
                        Physics.GetIgnoreLayerCollision(own.gameObject.layer, other.gameObject.layer) ||
                        Physics.GetIgnoreCollision(own, other)) continue;
                    if (!Physics.ComputePenetration(own, own.transform.position, own.transform.rotation,
                            other, other.transform.position, other.transform.rotation, out var direction, out float depth) ||
                        depth * 1000 <= best.mm) continue;
                    string path = other.name;
                    for (var t = other.transform.parent; t != null && t.parent != null; t = t.parent) path = t.name + "/" + path;
                    best = (depth * 1000, path, HplSpace.Position(direction));
                }
            }
            return best;
        }
    }
}
