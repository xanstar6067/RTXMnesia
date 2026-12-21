using System;
using System.Collections.Generic;
using System.Globalization;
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
        static readonly Vector3[] SupportDirections =
            (from x in Enumerable.Range(-2, 5)
             from y in Enumerable.Range(-2, 5)
             from z in Enumerable.Range(-2, 5)
             let direction = new Vector3(x, y, z)
             where direction != Vector3.zero
             select direction.normalized).Distinct().ToArray();

        public static void CompareMeshes() => CompareMeshes(false);
        public static void CheckSurfaces() => CompareMeshes(true);

        static void CompareMeshes(bool surfaces)
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            using var log = new StreamWriter(surfaces ? "Logs/PropSurfaces.tsv" : "Logs/PropCollisionFit.tsv");
            log.WriteLine(surfaces ? "map\tentity\tfile\tbody\tid\tshapes\tgap_mm\tpoint" :
                "map\tentity\tfile\tbody\tjoints\tmiss_mm\textra_mm\tsize_mm\tdirection\tmesh_count\tshape_count");
            var verticesByMesh = new Dictionary<Mesh, Vector3[]>();
            foreach (string file in Directory.GetFiles("Assets/AmnesiaImported/Levels/maps", "*.unity", SearchOption.AllDirectories)
                         .OrderBy(f => f, StringComparer.Ordinal))
            {
                HplGame.Reset();
                var scene = EditorSceneManager.OpenScene(file.Replace('\\', '/'));
                var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                map.runScript = false;
                map.disableEnemyAI = true;
                map.Build();
                var templates = map.transform.Find("EntityTemplates");
                if (templates != null)
                    foreach (Transform template in templates)
                        SpawnAuditTemplate(map, template.name);
                if (surfaces) Physics.SyncTransforms();
                foreach (var body in map.PhysicsWorld.Bodies.Where(b => !b.IsStatic && b.Collide))
                {
                    var root = body.Data.transform;
                    var frame = Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse;
                    var filters = root.GetComponentsInChildren<MeshFilter>(true)
                        .Where(f => f.sharedMesh != null && f.sharedMesh.isReadable && f.TryGetComponent<MeshRenderer>(out _)).ToArray();
                    if (surfaces)
                    {
                        if (body.Joints.Count == 0 && (body.Colliders.Length > 1 || body.Colliders.FirstOrDefault() is BoxCollider))
                            CheckSurface(log, scene.name, body, filters);
                        continue;
                    }
                    Vector3[] ReadVertices(Mesh mesh)
                    {
                        if (!verticesByMesh.TryGetValue(mesh, out var vertices))
                            verticesByMesh[mesh] = vertices = mesh.vertices.Distinct().ToArray();
                        return vertices;
                    }
                    var visual = filters.SelectMany(f =>
                    {
                        var transform = frame * f.transform.localToWorldMatrix;
                        return ReadVertices(f.sharedMesh).Select(v => transform.MultiplyPoint3x4(v));
                    }).ToArray();
                    var shapes = body.Colliders.Where(c => !c.isTrigger).Select(c =>
                        (collider: c, matrix: frame * c.transform.localToWorldMatrix,
                        vertices: c is MeshCollider m && m.sharedMesh != null && m.sharedMesh.isReadable
                            ? ReadVertices(m.sharedMesh) : null)).ToArray();
                    float miss = 0f, extra = 0f, size = 0f;
                    Vector3 worst = default;
                    if (visual.Length != 0 && shapes.Length != 0)
                    {
                        foreach (var dir in SupportDirections)
                        {
                            float meshMax = float.NegativeInfinity, meshMin = float.PositiveInfinity;
                            foreach (var v in visual)
                            {
                                float projection = Vector3.Dot(dir, v);
                                meshMax = Mathf.Max(meshMax, projection);
                                meshMin = Mathf.Min(meshMin, projection);
                            }
                            size = Mathf.Max(size, meshMax - meshMin);
                            float shapeMax = float.NegativeInfinity;
                            foreach (var shape in shapes)
                            {
                                var matrix = shape.matrix;
                                var d = matrix.transpose.MultiplyVector(dir);
                                float center = Vector3.Dot(dir, matrix.GetColumn(3));
                                float reach = shape.collider switch
                                {
                                    BoxCollider box => Vector3.Dot(d, box.center) +
                                        Vector3.Dot(new Vector3(Mathf.Abs(d.x), Mathf.Abs(d.y), Mathf.Abs(d.z)), box.size * 0.5f),
                                    SphereCollider sphere => Vector3.Dot(d, sphere.center) + sphere.radius *
                                        MaxScale(matrix),
                                    CapsuleCollider capsule => CapsuleSupport(matrix, dir, d, capsule),
                                    _ => float.NegativeInfinity
                                };
                                if (shape.vertices != null)
                                    foreach (var v in shape.vertices) reach = Mathf.Max(reach, Vector3.Dot(d, v));
                                shapeMax = Mathf.Max(shapeMax, center + reach);
                            }
                            if (float.IsNegativeInfinity(shapeMax)) continue;
                            if (meshMax - shapeMax > miss)
                            {
                                miss = meshMax - shapeMax;
                                worst = dir;
                            }
                            extra = Mathf.Max(extra, shapeMax - meshMax);
                        }
                    }
                    var entity = root.GetComponentInParent<RTXMnesia.World.AmnesiaEntity>(true);
                    log.WriteLine(FormattableString.Invariant($"{scene.name}\t{entity?.name}\t{entity?.file}\t{body.Name}\t{body.Joints.Count}\t{miss * 1000:F2}\t{extra * 1000:F2}\t{size * 1000:F2}\t{worst.x:F6},{worst.y:F6},{worst.z:F6}\t{filters.Length}\t{shapes.Length}"));
                }
                log.Flush();
                Debug.Log($"Compared prop geometry: {scene.name}");
            }
        }

        // Outer support planes cannot detect a missing panel inside the convex hull.
        static void CheckSurface(StreamWriter log, string scene, HplPhysicsBody body, MeshFilter[] filters)
        {
            var root = body.Data.transform;
            var entity = root.GetComponentInParent<RTXMnesia.World.AmnesiaEntity>(true);
            float worst = 0;
            Vector3 point = default;
            var shapes = body.Colliders.Where(c => !c.isTrigger && c.enabled && c is not MeshCollider { convex: false }).ToArray();
            if (shapes.Length == 0) return;
            void Sample(Vector3 p)
            {
                float gap = float.PositiveInfinity;
                foreach (var c in shapes)
                {
                    if (c.bounds.SqrDistance(p) >= gap) continue;
                    var q = Physics.ClosestPoint(p, c, c.transform.position, c.transform.rotation);
                    gap = Mathf.Min(gap, (p - q).sqrMagnitude);
                    if (gap <= worst) return;
                }
                worst = gap;
                point = root.InverseTransformPoint(p);
            }
            foreach (var f in filters)
            {
                if (!f.GetComponent<MeshRenderer>().enabled) continue;
                var v = f.sharedMesh.vertices.Select(f.transform.TransformPoint).ToArray();
                foreach (var p in v) Sample(p);
                var t = f.sharedMesh.triangles;
                for (int i = 0; i < t.Length; i += 3)
                    Sample((v[t[i]] + v[t[i+1]] + v[t[i+2]]) / 3f);
            }
            log.WriteLine(FormattableString.Invariant($"{scene}\t{entity?.name}\t{entity?.file}\t{body.Name}\t{body.Data.hplId}\t{shapes.Length}\t{Mathf.Sqrt(worst)*1000:F2}\t{point:F3}"));
        }

        const string TemplatePrefix = "__collision_audit_";

        static void SpawnAuditTemplate(HplMap map, string template) =>
            map.CreateEntity(TemplatePrefix + template, template, new Vector3(0f, 256f, 0f),
                Quaternion.identity, Vector3.one);

        static float MaxScale(Matrix4x4 matrix) =>
            Mathf.Max(((Vector3)matrix.GetColumn(0)).magnitude,
                Mathf.Max(((Vector3)matrix.GetColumn(1)).magnitude, ((Vector3)matrix.GetColumn(2)).magnitude));

        static float CapsuleSupport(Matrix4x4 matrix, Vector3 direction, Vector3 localDirection, CapsuleCollider capsule)
        {
            int axis = capsule.direction;
            Vector3 longitudinal = matrix.GetColumn(axis);
            float radius = capsule.radius * Mathf.Max(((Vector3)matrix.GetColumn((axis + 1) % 3)).magnitude,
                ((Vector3)matrix.GetColumn((axis + 2) % 3)).magnitude);
            float segment = Mathf.Max(0f, capsule.height * longitudinal.magnitude * 0.5f - radius);
            return Vector3.Dot(localDirection, capsule.center) + radius +
                segment * Mathf.Abs(Vector3.Dot(direction, longitudinal.normalized));
        }

        public static void DropCollisionCandidates() => DropCollisionCandidates("Logs/PropCollisionFit.tsv", "Logs/PropCollisionDrops.tsv");

        public static void RepeatCollisionDrops() =>
            DropCollisionCandidates("Logs/PropCollisionFitBeforeRefit.tsv", "Logs/PropCollisionDropsAfterRefit.tsv", true);

        static void DropCollisionCandidates(string fitReport, string dropReport, bool includeSmall = false)
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            using var log = new StreamWriter(dropReport);
            log.WriteLine("map\tbody\tfile\tgeometry_mm\tmin_mesh_mm\tsettled_mesh_mm\tasleep\ton_floor");
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                var candidates = File.ReadLines(fitReport).Skip(1).Select(line => line.Split('\t'))
                    .Where(row => row[4] == "0")
                    .Select(row => (row, miss: float.Parse(row[5], CultureInfo.InvariantCulture),
                        size: float.Parse(row[7], CultureInfo.InvariantCulture)))
                    .Where(r => r.miss >= 25f || r.miss >= 10f && (includeSmall || r.miss >= r.size * 0.1f))
                    .GroupBy(r => (file: r.row[2], body: r.row[2].Length > 0
                        ? r.row[3][r.row[1].Length..]
                        : r.row[3]))
                    .SelectMany(group =>
                    {
                        var ordered = group.OrderByDescending(r => r.miss).ToArray();
                        var original = ordered.FirstOrDefault(r => r.miss >= 25f || r.miss >= r.size * 0.1f);
                        return original.row != null && original.row != ordered[0].row
                            ? new[] { original, ordered[0] }
                            : new[] { ordered[0] };
                    })
                    .GroupBy(r => r.row[0]);
                var scenePaths = Directory.GetFiles("Assets/AmnesiaImported/Levels/maps", "*.unity", SearchOption.AllDirectories)
                    .ToDictionary(Path.GetFileNameWithoutExtension, f => f.Replace('\\', '/'));
                foreach (var scene in candidates)
                {
                    HplGame.Reset();
                    EditorSceneManager.OpenScene(scenePaths[scene.Key]);
                    var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
                    map.runScript = false;
                    map.disableEnemyAI = true;
                    map.Build();
                    const float plane = 128f;
                    var floor = new GameObject("Collision audit floor").AddComponent<BoxCollider>();
                    floor.center = new Vector3(0f, plane - 0.25f, 0f);
                    floor.size = new Vector3(16f, 0.5f, 16f);
                    foreach (var candidate in scene)
                    {
                        var entityName = candidate.row[1];
                        if (entityName.StartsWith(TemplatePrefix, StringComparison.Ordinal) &&
                            !map.PhysicsWorld.Bodies.Any(b => b.Name == candidate.row[3]))
                            SpawnAuditTemplate(map, entityName[TemplatePrefix.Length..]);
                        var body = map.PhysicsWorld.Bodies.First(b => b.Name == candidate.row[3]);
                        var source = body.Data.GetComponentInParent<RTXMnesia.World.AmnesiaEntity>(true);
                        if (source != null && !source.gameObject.activeSelf) source.gameObject.SetActive(true);
                        var rb = body.Rigidbody;
                        var visuals = rb.GetComponentsInChildren<MeshFilter>(true)
                            .Where(f => f.sharedMesh != null && f.sharedMesh.isReadable && f.TryGetComponent<MeshRenderer>(out _))
                            .Select(f => (f.transform, f.sharedMesh.vertices)).ToArray();
                        float Gap() => (visuals.Min(mesh => mesh.vertices.Min(v => mesh.transform.TransformPoint(v).y)) - plane) * 1000f;
                        var xyz = candidate.row[8].Split(',').Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                        body.Active = true;
                        rb.position = Vector3.up * (plane + Mathf.Max(0.3f, candidate.size * 0.001f));
                        rb.rotation = Quaternion.FromToRotation(new Vector3(xyz[0], xyz[1], xyz[2]), Vector3.down);
                        rb.linearVelocity = rb.angularVelocity = Vector3.zero;
                        rb.WakeUp();
                        Physics.SyncTransforms();
                        float min = float.PositiveInfinity;
                        for (int step = 0; step < 300; step++)
                        {
                            map.PhysicsWorld.Step(Time.fixedDeltaTime);
                            min = Mathf.Min(min, Gap());
                        }
                        bool onFloor = body.Colliders.Any(c => c.enabled &&
                            Mathf.Abs(c.bounds.min.y - plane) < 0.01f &&
                            floor.bounds.Contains(new Vector3(c.bounds.center.x, plane, c.bounds.center.z)));
                        log.WriteLine(FormattableString.Invariant($"{scene.Key}\t{body.Name}\t{source?.file ?? candidate.row[2]}\t{candidate.miss:F2}\t{min:F2}\t{Gap():F2}\t{rb.IsSleeping()}\t{onFloor}"));
                        log.Flush();
                        body.Active = false;
                    }
                }
            }
            finally { Physics.simulationMode = mode; }
        }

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

        internal static (float mm, string other, Vector3 direction) Deepest(HplPhysicsBody body)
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
