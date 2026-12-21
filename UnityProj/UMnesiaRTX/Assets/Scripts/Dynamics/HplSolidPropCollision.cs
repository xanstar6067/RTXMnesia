using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RTXMnesia.World;
using UnityEngine;

namespace RTXMnesia.Dynamics
{
    static class HplSolidPropCollision
    {
        static readonly Dictionary<Mesh, Mesh> ConvexEnvelopes = new();
        // Rigid items confirmed by the geometry audit. Do not select mixed soft props or mechanisms.
        static readonly HashSet<string> RigidItems = new(StringComparer.Ordinal)
        {
            "amnesia_bottle", "chemical_jar01", "chemical_jar02", "chemical_jar03",
            "chemical_jar04", "flask01", "wine01_broken", "wine01_pieces",
            "wine02_pieces", "barrel01", "barrel01_broken", "barrel01_pieces",
            "vase01_broken", "vase02", "vase02_broken", "vase02_ghost",
            "wood_box01", "wood_box01_breakable", "wood_box01_broken", "wood_box02_broken",
            "wood_box03", "wood_box03_broken", "wood_box_small01_broken", "wood_box_small01_broken_nolife",
            "dungeon_small01", "rock_large01_push", "rock_med01_push", "rock_med02_push",
            "stone_med01_brown", "stone_small01", "stone_small01_brown", "brick_broken02",
            "rock_debris01", "rock_debris02", "rock_debris03", "rock_debris_brown01",
            "rock_debris_brown02", "ink_bottle", "ink_bottle_broken", "castle_broken",
            "castle_arched01_broken", "cellar_wood01_broken", "mansion_broken", "prison_broken",
            "prison_section_broken", "sewer_arched_broken", "brick", "coal",
            "sledge", "two_man_saw", "wooden_board03", "chair_metal",
            // Keep the five authored boxes of chest_of_drawers_nice_broken. Fitting drops a wall and the floor.
            "chair_wood", "chair_wood02", "chair_wood02_broken",
            "chest_of_drawers_simple_broken", "crank_wood_no_mount_item", "padlock_broken", "rock_small",
            "wooden_boards_block_broken", "bone_saw", "coins_large", "crowbar",
            "glass_container", "glass_container_filled", "hand_drill_part01", "hand_drill_part02",
            "hand_drill_part03", "orbpiece_crimson", "orbpiece_emerald", "orbpiece_indigo",
            "orbpiece_scarlet", "orbpiece_turquoise", "potion_oil_large", "stone_chipper",
            "wooden_bucket", "wooden_bucket_filled", "butcher_knife", "plate_broken",
            "human_bone", "human_skull", "arabic_carafe", "arabic_statue",
            "arabic_statue_gold", "cross_small_metal", "genie_bottle", "bottle_absinthe_broken",
            "brick_broken", "dungeon_wall_broken_stone01", "dungeon_wall_broken_stone02", "dungeon_wall_broken_stone03",
            "dungeon_wall_broken_stone04", "violin", "wooden_slide_door_destroyed", "cell_breakable_wall_broken",
            "cell_breakable_wall_support_broken", "elevator_cogwheel01", "elevator_cogwheel03", "key_jar_broken",
            "mansionbase_large_window_broken", "mansionbase_secret_passage_broken", "wood_blocking_pulley_broken", "wriggle_prison_bar_item",
            "armour_nice_complete", "storage_box_wood02_moveable", "chisel", "dissect_knife",
            "plane", "saw", "shovel", "crowbar_broken",
            "pipe_piece", "ladder_grab", "cell_breakable_wall_fragment02",
            "cell_breakable_wall_fragment01", "cell_breakable_wall_fragment03", "key_tomb_rusty", "basket",
            "control_room_pipe02", "control_room_pipe03", "control_room_chain_weight", "control_room_chain_weight02",
            "strappado_shackles", "lift_wood",
        };

        public static Collider[] Fit(AmnesiaBody body, string file, AmnesiaJoint[] joints)
        {
            if (body.mass <= 0f || !body.collideNonCharacter || string.IsNullOrEmpty(file) ||
                Array.Exists(joints, joint => joint.childBody == body || joint.parentBody == body)) return null;
            bool gear = file.StartsWith("entities/equipment/cogwheels/", StringComparison.Ordinal) ||
                        file.StartsWith("entities/special/elevator_cogwheel/", StringComparison.Ordinal);
            if (!gear && !RigidItems.Contains(Path.GetFileNameWithoutExtension(file))) return null;

            var old = body.GetComponentsInChildren<Collider>(true);
            if (old.Length == 0 || Array.Exists(old, c => !c.enabled || c.isTrigger ||
                c is not (BoxCollider or SphereCollider or CapsuleCollider or MeshCollider { sharedMesh: not null }))) return null;
            var meshes = body.GetComponentsInChildren<MeshFilter>(true).Where(f => f.sharedMesh != null &&
                f.TryGetComponent<MeshRenderer>(out var renderer) && renderer.enabled).ToArray();
            if (meshes.Length == 0 || Array.Exists(meshes, f => !f.sharedMesh.isReadable)) return null;

            bool solidRock = file.StartsWith("entities/debris/rock/", StringComparison.Ordinal) ||
                             file.StartsWith("entities/debris/rock_debris/", StringComparison.Ordinal);
            bool thinFragments = file == "entities/kitchen/plate/plate_broken.ent" ||
                                 file == "entities/bottle/wine01/wine01_pieces.ent" ||
                                 file == "entities/bottle/wine02/wine02_pieces.ent";
            if (!thinFragments && (old.Length == 1 || solidRock) && meshes.Length == 1)
            {
                var mesh = meshes[0].sharedMesh;
                var shape = new GameObject(old[0].name) { layer = old[0].gameObject.layer };
                shape.transform.SetParent(meshes[0].transform, false);
                var hull = shape.AddComponent<MeshCollider>();
                hull.convex = true;
                bool smallHull = mesh.vertexCount <= 80 ||
                    (file == "entities/container/wood_box01/wood_box01_broken.ent" &&
                     mesh.vertices.Distinct().Take(81).Count() <= 80);
                hull.sharedMesh = smallHull ? mesh : GetEnvelope(mesh);
                hull.sharedMaterial = old[0].sharedMaterial;
                hull.contactOffset = old[0].contactOffset;
                foreach (var collider in old) collider.enabled = false;
                return new Collider[] { hull };
            }

            // Loose, tightly packed shards can eject each other if a face bridges two pieces.
            bool fitFaces = gear || Path.GetFileNameWithoutExtension(file) is
                "chest_of_drawers_simple_broken" or "chair_wood" or "chair_wood02" or "chair_wood02_broken" or
                "chair_metal" or "saw" or "bone_saw" or "sledge" or "chisel" or "shovel" or
                "wood_box01_broken" or "wood_box02_broken" or "wood_box_small01_broken" or
                "wood_box_small01_broken_nolife" or "barrel01" or "sewer_arched_broken" or
                "control_room_chain_weight" or "control_room_chain_weight02" or "control_room_pipe02" or "control_room_pipe03";
            return FitCompound(body, old, meshes, !thinFragments, fitFaces);
        }

        // Fit separate pieces in the authored orientations to retain the openings of gears and other props.
        static Collider[] FitCompound(AmnesiaBody body, Collider[] old, MeshFilter[] meshes, bool allowEnvelope, bool fitFaces)
        {
            var frames = new Matrix4x4[old.Length];
            var inverseFrames = new Matrix4x4[old.Length];
            var source = new Bounds[old.Length];
            var target = new Bounds[old.Length];
            var used = new bool[old.Length];
            var piecePoints = allowEnvelope ? Enumerable.Range(0, old.Length).Select(_ => new List<Vector3>()).ToArray() : null;
            var rootFromWorld = body.transform.worldToLocalMatrix;
            Bounds authored = default;
            for (int i = 0; i < old.Length; i++)
            {
                frames[i] = rootFromWorld * old[i].transform.localToWorldMatrix;
                inverseFrames[i] = frames[i].inverse;
                source[i] = LocalBounds(old[i]);
                for (int corner = 0; corner < 8; corner++)
                {
                    var sign = new Vector3((corner & 1) == 0 ? -1 : 1,
                        (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1);
                    Vector3 point = frames[i].MultiplyPoint3x4(source[i].center + Vector3.Scale(source[i].extents, sign));
                    if (i == 0 && corner == 0) authored = new Bounds(point, Vector3.zero);
                    else authored.Encapsulate(point);
                }
            }
            var vertices = meshes.Select(f =>
            {
                var matrix = rootFromWorld * f.transform.localToWorldMatrix;
                return f.sharedMesh.vertices.Select(matrix.MultiplyPoint3x4).ToArray();
            }).ToArray();
            var first = vertices.FirstOrDefault(v => v.Length != 0);
            if (first == null) return null;
            Bounds visual = new(first[0], Vector3.zero);
            foreach (var mesh in vertices)
                foreach (var point in mesh) visual.Encapsulate(point);
            Vector3 offset = visual.center - authored.center;
            // Use the center delta only to assign vertices to corresponding pieces on badly shifted props.
            if (offset.magnitude < authored.size.magnitude * 0.2f) offset = Vector3.zero;
            // A panel's corners can all be closer to its neighbours. Assign whole triangles
            // to one convex piece so the interior remains solid even across a shared edge.
            for (int m = 0; m < meshes.Length; m++)
            {
                var v = vertices[m];
                var ranks = fitFaces ? new float[v.Length * old.Length] : null;
                void Include(int piece, Vector3 vertex)
                {
                    Vector3 p = inverseFrames[piece].MultiplyPoint3x4(vertex);
                    piecePoints?[piece].Add(p);
                    if (used[piece]) target[piece].Encapsulate(p);
                    else target[piece] = new Bounds(p, Vector3.zero);
                    used[piece] = true;
                }
                for (int j = 0; j < v.Length; j++)
                {
                    Vector3 reference = v[j] - offset;
                    int best = 0;
                    float nearest = float.PositiveInfinity;
                    for (int i = 0; i < old.Length; i++)
                    {
                        Vector3 local = inverseFrames[i].MultiplyPoint3x4(reference);
                        Vector3 surface = frames[i].MultiplyPoint3x4(source[i].ClosestPoint(local));
                        Vector3 center = frames[i].MultiplyPoint3x4(source[i].center);
                        float rank = (reference - surface).sqrMagnitude + (fitFaces ? 0.001f : 0.01f) * (reference - center).sqrMagnitude;
                        if (fitFaces) ranks[j * old.Length + i] = rank;
                        else if (rank < nearest) { best = i; nearest = rank; }
                    }
                    if (!fitFaces) Include(best, v[j]);
                }
                if (!fitFaces) continue;
                var triangles = meshes[m].sharedMesh.triangles;
                for (int t = 0; t < triangles.Length; t += 3)
                {
                    float nearest = float.PositiveInfinity;
                    int best = 0;
                    for (int i = 0; i < old.Length; i++)
                    {
                        float rank = ranks[triangles[t] * old.Length + i] + ranks[triangles[t+1] * old.Length + i]
                            + ranks[triangles[t+2] * old.Length + i];
                        if (rank >= nearest) continue;
                        best = i;
                        nearest = rank;
                    }
                    for (int j = t; j < t + 3; j++)
                        Include(best, v[triangles[j]]);
                }
            }
            if (!used.Contains(true)) return null;
            var result = new List<Collider>(old.Length);
            for (int i = 0; i < old.Length; i++)
            {
                if (!used[i])
                {
                    old[i].enabled = false;
                    continue;
                }
                if (piecePoints != null && NeedsEnvelope(piecePoints[i], target[i], old[i].transform.lossyScale))
                {
                    var hull = old[i].gameObject.AddComponent<MeshCollider>();
                    hull.convex = true;
                    hull.sharedMesh = MakeEnvelope(piecePoints[i], "Prop collision segment");
                    hull.sharedMaterial = old[i].sharedMaterial;
                    hull.contactOffset = old[i].contactOffset;
                    old[i].enabled = false;
                    result.Add(hull);
                    continue;
                }
                var box = old[i] as BoxCollider;
                if (box == null)
                {
                    old[i].enabled = false;
                    box = old[i].gameObject.AddComponent<BoxCollider>();
                    box.sharedMaterial = old[i].sharedMaterial;
                    box.contactOffset = old[i].contactOffset;
                }
                box.center = target[i].center;
                box.size = Vector3.Max(target[i].size, Vector3.one * 0.004f);
                result.Add(box);
            }
            return result.ToArray();
        }

        static bool NeedsEnvelope(List<Vector3> points, Bounds bounds, Vector3 scale)
        {
            scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
            Vector3 size = Vector3.Scale(bounds.size, scale);
            if (points.Count < 8 || Mathf.Min(size.x, Mathf.Min(size.y, size.z)) < 0.015f) return false;
            for (int x = -1; x <= 1; x += 2)
            for (int y = -1; y <= 1; y += 2)
            for (int z = -1; z <= 1; z += 2)
            {
                var axis = Vector3.Scale(new Vector3(x, y, z).normalized, scale);
                float corner = Vector3.Dot(axis, bounds.center) + (size.x + size.y + size.z) / Mathf.Sqrt(3f) * 0.5f;
                if (corner - points.Max(v => Vector3.Dot(v, axis)) > 0.02f) return true;
            }
            return false;
        }

        // Bound complex solid meshes with at most 26 support planes, below PhysX's convex polygon limit.
        static Mesh GetEnvelope(Mesh source)
        {
            if (ConvexEnvelopes.TryGetValue(source, out Mesh existing) && existing != null) return existing;
            return ConvexEnvelopes[source] = MakeEnvelope(source.vertices, source.name + " collision envelope");
        }

        static Mesh MakeEnvelope(IReadOnlyList<Vector3> points, string name)
        {
            var planes = new List<(Vector3 normal, float extent)>();
            for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++)
            for (int z = -1; z <= 1; z++)
            {
                if (x == 0 && y == 0 && z == 0) continue;
                var normal = new Vector3(x, y, z).normalized;
                planes.Add((normal, points.Max(v => Vector3.Dot(v, normal)) + 0.0005f));
            }
            var corners = new List<Vector3>();
            for (int i = 0; i < planes.Count; i++)
            for (int j = i + 1; j < planes.Count; j++)
            for (int k = j + 1; k < planes.Count; k++)
            {
                var a = planes[i];
                var b = planes[j];
                var c = planes[k];
                Vector3 cross = Vector3.Cross(b.normal, c.normal);
                float determinant = Vector3.Dot(a.normal, cross);
                if (Mathf.Abs(determinant) < 0.001f) continue;
                Vector3 corner = (a.extent * cross + b.extent * Vector3.Cross(c.normal, a.normal) +
                                  c.extent * Vector3.Cross(a.normal, b.normal)) / determinant;
                if (planes.Any(p => Vector3.Dot(p.normal, corner) > p.extent + 0.00003f) ||
                    corners.Exists(v => (v - corner).sqrMagnitude < 0.0000000009f)) continue;
                corners.Add(corner);
            }
            var triangles = new List<int>();
            foreach (var plane in planes)
            {
                var face = Enumerable.Range(0, corners.Count)
                    .Where(i => Mathf.Abs(Vector3.Dot(corners[i], plane.normal) - plane.extent) < 0.00004f).ToArray();
                if (face.Length < 3) continue;
                Vector3 center = face.Aggregate(Vector3.zero, (sum, i) => sum + corners[i]) / face.Length;
                Vector3 u = Vector3.Cross(plane.normal, Mathf.Abs(plane.normal.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                Vector3 v = Vector3.Cross(plane.normal, u);
                var sorted = face.OrderBy(i => Mathf.Atan2(Vector3.Dot(corners[i] - center, v),
                    Vector3.Dot(corners[i] - center, u))).ToArray();
                for (int i = 1; i + 1 < sorted.Length; i++)
                {
                    triangles.Add(sorted[0]);
                    triangles.Add(sorted[i]);
                    triangles.Add(sorted[i + 1]);
                }
            }
            var mesh = new Mesh { name = name, hideFlags = HideFlags.DontSaveInEditor | HideFlags.DontSaveInBuild };
            mesh.SetVertices(corners);
            mesh.SetTriangles(triangles, 0);
            return mesh;
        }

        static Bounds LocalBounds(Collider shape)
        {
            if (shape is BoxCollider box) return new Bounds(box.center, box.size);
            if (shape is SphereCollider sphere) return new Bounds(sphere.center, Vector3.one * (2f * sphere.radius));
            if (shape is MeshCollider mesh && mesh.sharedMesh != null) return mesh.sharedMesh.bounds;
            var capsule = (CapsuleCollider)shape;
            Vector3 size = Vector3.one * (2f * capsule.radius);
            size[capsule.direction] = capsule.height;
            return new Bounds(capsule.center, size);
        }
    }
}
