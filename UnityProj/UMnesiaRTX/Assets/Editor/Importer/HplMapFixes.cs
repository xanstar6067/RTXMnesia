using System;
using System.Collections.Generic;
using System.Linq;
using RTXMnesia.Hpl;
using UnityEngine;
using UnityEngine.Rendering;

namespace RTXMnesia.Importer
{
    /// <summary>
    /// Local corrections to imported maps (docs/Reference/LevelImport.md, «Правки карт»).
    /// </summary>
    static class HplMapFixes
    {
        const string ControlRoom = "maps/main/ch02/17_control_room.map";
        const string Cistern = "maps/main/ch02/18_cistern.map";
        const string Transept = "maps/main/ch02/23_torture_transept.map";
        const string Choir = "maps/main/ch02/24_torture_choir_east.map";
        const string ChancelRedux = "maps/main/ch03/27_torture_chancel_redux.map";
        const string InnerSanctum = "maps/main/ch03/28_inner_sanctum.map";

        static bool IsMap(string map, string expected) =>
            string.Equals(map.Replace('\\', '/'), expected, StringComparison.OrdinalIgnoreCase);

        public static bool SkipStatic(string map, string name, ImportLog log)
        {
            if (name != "filth_rust02_2" || !IsMap(map, ControlRoom)) return false;
            log.Info($"Map fix: removed floating rust plane {name} and its collision");
            return true;
        }

        public static Vector2 PlaneUvOffset(string map, int id, string name, ImportLog log)
        {
            // End panels at the two seams below the bridge. Their neighbors span 7.5 texture repeats.
            if (id is not (1372 or 1379) || !IsMap(map, Choir)) return Vector2.zero;
            log.Info($"Map fix: aligned U phase of {name} (ID {id}) below the bridge");
            return new Vector2(0.5f, 0f);
        }

        public static bool AlignTranseptPaving(string map, int id) =>
            id is (>= 266 and <= 270) or 288 or 289 or 2252 or 2970 && IsMap(map, Transept);

        public static Vector3 PlaneRotation(string map, int id, Vector3 authored)
        {
            if (!AlignTranseptPaving(map, id)) return authored;
            // These nine world-aligned quads have nearly cardinal rotations. The small errors
            // accumulate over the length of each quad and expose the edge between neighbors.
            return new Vector3(0f, id is 2252 or 2970 ? Mathf.PI : Mathf.PI / 2f, 0f);
        }

        public static void JoinTranseptWallBases(string map, Transform statics, Func<Mesh, Mesh> add, ImportLog log)
        {
            if (!IsMap(map, Transept)) return;
            const string wall = "church_wallchurch_window_";
            var ends = new List<(MeshFilter filter, (Vector3 local, Vector3 world)[] vertices)>();
            foreach (Transform root in statics)
            {
                if (!root.name.StartsWith(wall, StringComparison.Ordinal)) continue;
                bool corner = root.name.StartsWith(wall + "green_corner_concave_large_", StringComparison.Ordinal);
                foreach (var filter in root.GetComponentsInChildren<MeshFilter>())
                {
                    if (filter.sharedMesh == null || !filter.sharedMesh.isReadable ||
                        filter.GetComponent<MeshRenderer>()?.sharedMaterial?.name != "church_window") continue;
                    AddEnd(filter, root, false, 2.25f, 0f);
                    if (corner) AddEnd(filter, root, true, 12.2991f, 9.95088f);
                    else AddEnd(filter, root, false, -2.25f, 0f);
                }
            }

            var edits = new Dictionary<MeshFilter, Dictionary<Vector3, Vector3>>();
            int joins = 0;
            for (int i = 0; i < ends.Count; i++)
            {
                var (a, first) = ends[i];
                for (int j = i + 1; j < ends.Count; j++)
                {
                    var (b, second) = ends[j];
                    if (a == b || !first.Zip(second, (p, q) => (p.world - q.world).sqrMagnitude)
                        .All(distance => distance < 0.1f * 0.1f))
                        continue;
                    for (int k = 0; k < first.Length; k++)
                    {
                        var midpoint = (first[k].world + second[k].world) * 0.5f;
                        SetVertex(a, first[k].local, midpoint);
                        SetVertex(b, second[k].local, midpoint);
                    }
                    joins++;
                    break;
                }
            }

            foreach (var (filter, replacements) in edits)
            {
                var mesh = UnityEngine.Object.Instantiate(filter.sharedMesh);
                mesh.name = filter.sharedMesh.name + "_joined_base";
                var vertices = mesh.vertices;
                for (int i = 0; i < vertices.Length; i++)
                    if (replacements.TryGetValue(vertices[i], out var position)) vertices[i] = position;
                mesh.vertices = vertices;
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                filter.sharedMesh = add(mesh);
            }
            log.Info($"Map fix: joined {joins} church wall base seams in the Transept");

            void AddEnd(MeshFilter filter, Transform root, bool turn, float edge, float depthOffset)
            {
                // The four points of the front molding, from the rear of its cap to the lip.
                // The large corner has a perpendicular copy of the same cross-section.
                var toRoot = root.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var points = filter.sharedMesh.vertices.Distinct().Select(vertex =>
                {
                    var hpl = HplSpace.Position(toRoot.MultiplyPoint3x4(vertex));
                    return (vertex, hpl.y, along: turn ? hpl.z : hpl.x, depth: (turn ? hpl.x : hpl.z) + depthOffset);
                }).Where(p => Mathf.Abs(p.along - edge) < 0.0025f && p.y < 0.38f && p.depth < -0.85f &&
                    (Mathf.Abs(p.depth + 1.25f) > 0.004f || p.y > 0.3f)).OrderBy(p => p.depth)
                    .Select(p => (p.vertex, filter.transform.TransformPoint(p.vertex))).ToArray();
                if (points.Length == 4) ends.Add((filter, points));
                else log.Warn($"Map fix: expected 4 vertices at the base of {root.name}, found {points.Length}");
            }

            void SetVertex(MeshFilter filter, Vector3 original, Vector3 world)
            {
                if (!edits.TryGetValue(filter, out var replacements)) edits[filter] = replacements = new();
                replacements[original] = filter.transform.InverseTransformPoint(world);
            }
        }

        public static void JoinChancelBridgeDeck(string map, Transform statics, Func<Mesh, Mesh> add, ImportLog log)
        {
            if (!IsMap(map, ChancelRedux)) return;

            Join("pillar_hub_bridge_broken01_5", "pillar_hub_bridge_7", false);
            Join("pillar_hub_bridge_broken01_6", "pillar_hub_bridge_9", true);

            void Join(string brokenName, string levelName, bool reversed)
            {
                var broken = statics.Find(brokenName);
                var level = statics.Find(levelName);
                var filter = broken ? broken.Find("pCube2")?.GetComponent<MeshFilter>() : null;
                if (!filter || !level || !filter.sharedMesh || !filter.sharedMesh.isReadable)
                {
                    log.Warn($"Map fix: cannot find the deck join between {brokenName} and {levelName}");
                    return;
                }

                var source = filter.sharedMesh;
                var mesh = UnityEngine.Object.Instantiate(source);
                mesh.name = source.name + "_joined_deck";
                var vertices = mesh.vertices;
                var uv = mesh.uv;
                var toBroken = broken.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var levelToMesh = filter.transform.worldToLocalMatrix * level.localToWorldMatrix;
                int joined = 0;
                for (int i = 0; i < vertices.Length; i++)
                {
                    Vector3 local = toBroken.MultiplyPoint3x4(vertices[i]);
                    // Only the intact cross-section meets the level span. Keep the tilt and
                    // the fractured end of each model where they are.
                    if (Mathf.Abs(local.z - 2f) < .001f)
                    {
                        var end = new Vector3(reversed ? -local.x : local.x, local.y, reversed ? 2f : -2f);
                        vertices[i] = levelToMesh.MultiplyPoint3x4(end);
                        joined++;
                    }

                    // Reflect the deck's atlas island to meet the same edge of the stone pattern.
                    // Other islands (railings, supports and underside) retain their authored UVs.
                    var texel = uv[i];
                    if (texel.x < .5737f || texel.x > .6741f || texel.y < .0058f || texel.y > .2048f)
                        continue;
                    uv[i] = reversed ? new Vector2(1.247775f - texel.x, texel.y) :
                        new Vector2(texel.x, .210637f - texel.y);
                }
                mesh.vertices = vertices;
                mesh.uv = uv;
                mesh.RecalculateTangents();
                mesh.RecalculateBounds();
                filter.sharedMesh = add(mesh);
                if (filter.TryGetComponent<MeshCollider>(out var collider) && collider.sharedMesh == source)
                    collider.sharedMesh = filter.sharedMesh;
                log.Info($"Map fix: joined {joined} bridge vertices between {brokenName} and {levelName}");
            }
        }

        public static void AlignCastleWallRuns(string map, Transform statics, Func<Material, Material> addMaterial,
            Func<Mesh, Mesh> addMesh, ImportLog log)
        {
            bool cistern = IsMap(map, Cistern);
            if (!cistern && !IsMap(map, InnerSanctum)) return;
            string atlas = cistern ? "castlebase_wall_extension" : "castlebase_wall";
            string wall = cistern ? "wall_default_extension_" : "wall_default_";
            const string transition = "wall_castlebase_transition_";
            var walls = statics.Cast<Transform>()
                .Where(t => IsStraightWall(t.name))
                .Select(t => (root: t, face: t.GetComponentsInChildren<MeshRenderer>().FirstOrDefault(r =>
                        r.sharedMaterial && r.sharedMaterial.name == atlas),
                    half: t.name.Contains("_short_", StringComparison.Ordinal) ? 1f : 2f,
                    broken: t.name.StartsWith(transition + "broken_", StringComparison.Ordinal)))
                .Where(w => w.face)
                .ToArray();
            if (walls.Length == 0) return;
            var material = addMaterial(WithoutPixelDisplacement(walls[0].face.sharedMaterial));
            if (!cistern)
                foreach (var face in statics.GetComponentsInChildren<MeshRenderer>())
                    if (face.sharedMaterial && face.sharedMaterial.name == atlas)
                        face.sharedMaterial = material;
            var meshes = new Dictionary<(Mesh, float), Mesh>();

            int seams = 0;
            // The profile is symmetric and the atlas is not tileable. Alternate the visible profile on straight
            // runs so matching ends share the same texels. The separate collision shapes stay in place.
            foreach (var line in walls.GroupBy(w => (right: Vector3Int.RoundToInt(w.root.right),
                plane: Mathf.RoundToInt(Vector3.Dot(w.root.position, Vector3Int.RoundToInt(w.root.forward)) * 1000),
                height: Mathf.RoundToInt(w.root.position.y * 1000))))
            {
                var panels = line.OrderBy(w => Vector3.Dot(w.root.position, line.Key.right)).ToArray();
                for (int first = 0, last; first < panels.Length; first = last + 1)
                {
                    last = first;
                    while (last + 1 < panels.Length && Mathf.Abs(Vector3.Dot(panels[last + 1].root.position -
                        panels[last].root.position, line.Key.right) - panels[last].half - panels[last + 1].half) < .001f)
                        last++;
                    if (first == last) continue;

                    // Keep the broken profile in its original orientation. Otherwise the short model's shared
                    // atlas edge (+X) must face inward if it closes the run.
                    int broken = Array.FindIndex(panels, first, last - first + 1, p => p.broken);
                    bool mirror = broken >= first ? (broken - first) % 2 != 0 :
                        panels[last].half == 1f && (last - first) % 2 == 0;
                    for (int i = first; i <= last; i++, mirror = !mirror)
                    {
                        var panel = panels[i];
                        var filter = panel.face.GetComponent<MeshFilter>();
                        var mesh = filter.sharedMesh;
                        float scale = mirror && !panel.broken ? -1f : 1f;
                        if (panel.half == 1f && i > first && i < last)
                        {
                            // The short insert between two full walls needs both atlas ends.
                            mesh = panels[i + 1].face.GetComponent<MeshFilter>().sharedMesh;
                            scale *= .5f;
                        }
                        if (scale != 1f)
                        {
                            var key = (mesh, scale);
                            if (!meshes.TryGetValue(key, out var variant))
                                meshes[key] = variant = addMesh(ScaleWallMesh(mesh, scale));
                            mesh = variant;
                        }
                        filter.sharedMesh = mesh;
                        panel.face.sharedMaterial = material;
                    }
                    seams += last - first;
                }
            }
            log.Info($"Map fix: aligned {seams} wall joins in {map}");

            bool IsStraightWall(string name)
            {
                if (cistern)
                    return name.StartsWith(wall, StringComparison.Ordinal) ||
                        name.StartsWith(transition, StringComparison.Ordinal);
                if (!name.StartsWith(wall, StringComparison.Ordinal)) return false;
                var suffix = name.AsSpan(wall.Length);
                if (suffix.StartsWith("short_", StringComparison.Ordinal)) suffix = suffix.Slice("short_".Length);
                return int.TryParse(suffix, out _);
            }
        }

        public static void PreserveCisternColumnProfiles(string map, Transform statics, Func<Material, Material> addMaterial,
            ImportLog log)
        {
            if (!IsMap(map, Cistern)) return;
            var columns = statics.Cast<Transform>().Where(t => t.name.StartsWith("wall_welder_stone_", StringComparison.Ordinal))
                .SelectMany(t => t.GetComponentsInChildren<MeshRenderer>())
                .Where(r => r.sharedMaterial && r.sharedMaterial.name == "cistern_stone")
                .ToArray();
            if (columns.Length == 0) return;
            var material = WithoutPixelDisplacement(columns[0].sharedMaterial);
            // These fragments have thin edges and a shared visual/collision profile. Keep the profile
            // in both texture sets and use normal maps for the relief.
            material.SetOverrideTag(HplReliefSet.NoGeometryDisplacementTag, "1");
            material = addMaterial(material);
            foreach (var column in columns) column.sharedMaterial = material;
            log.Info($"Map fix: preserved the profiles of {columns.Length} stone column fragments in the Cistern");
        }

        static Material WithoutPixelDisplacement(Material source)
        {
            var material = new Material(source) { name = source.name };
            material.SetOverrideTag(HplTextureSet.NoPixelDisplacementTag, "1");
            material.SetFloat("_DisplacementMode", 0f);
            UnityEngine.Rendering.HighDefinition.HDMaterial.ValidateMaterial(material);
            return material;
        }

        static Mesh ScaleWallMesh(Mesh source, float scale)
        {
            var mesh = UnityEngine.Object.Instantiate(source);
            mesh.name = source.name + (scale < 0f ? " (mirrored)" : "") + (Mathf.Abs(scale) < 1f ? " (short)" : "");
            var positions = mesh.vertices;
            var normals = mesh.normals;
            for (int i = 0; i < positions.Length; i++)
            {
                positions[i].x *= scale;
                normals[i].x /= scale;
                normals[i].Normalize();
            }
            mesh.vertices = positions;
            mesh.normals = normals;
            if (scale < 0f)
            {
                for (int slot = 0; slot < mesh.subMeshCount; slot++)
                {
                    var triangles = mesh.GetTriangles(slot);
                    for (int i = 0; i < triangles.Length; i += 3)
                        (triangles[i], triangles[i + 1]) = (triangles[i + 1], triangles[i]);
                    mesh.SetTriangles(triangles, slot, false);
                }
            }
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        readonly struct Trim
        {
            public readonly string map, name;
            public readonly Vector3 normal;
            public readonly float distance;
            public Trim(string map, string name, Vector3 normal, float distance) { this.map = map; this.name = name; this.normal = normal; this.distance = distance; }
        }

        static readonly Trim[] Trims =
        {
            // Report 21-14-53: the 4 m wall module goes 1.37 m out of the wall wall_default_square_brick_7 (face
            // x = 2.222) into the room, a one-sided sliver seen from one side only. The game's map_cache has it too.
            // Cut 3 cm inside that wall; the rest of the module is the wall of the room behind it.
            new("maps/main/ch01/00_rainy_hall.map", "wall_default_4", new Vector3(1f, 0f, 0f), 2.25f),
        };

        /// <summary>Corrects the placed instance; new meshes go through <paramref name="add"/>.</summary>
        public static void Apply(string mapRelative, GameObject go, Func<Mesh, Mesh> add, ImportLog log)
        {
            if (go.name == "church_wall_church_floor_emblem_1" && IsMap(mapRelative, Transept))
                AlignFloorEmblem(go, add, log);

            foreach (var trim in Trims)
            {
                if (go.name != trim.name || !IsMap(mapRelative, trim.map)) continue;
                var plane = new Plane(HplSpace.Direction(trim.normal), 0f) { distance = -trim.distance };
                int meshes = 0, boxes = 0, removed = 0;
                var cut = new Dictionary<Mesh, Mesh>();
                foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (filter.sharedMesh == null) continue;
                    var mesh = Cut(filter.sharedMesh, filter.transform.localToWorldMatrix, plane, add);
                    if (mesh == filter.sharedMesh) continue;
                    cut[filter.sharedMesh] = mesh;
                    filter.sharedMesh = mesh;
                    meshes++;
                }
                foreach (var collider in go.GetComponentsInChildren<Collider>(true))
                {
                    switch (collider)
                    {
                        case MeshCollider mc when mc.sharedMesh != null:
                            if (!cut.TryGetValue(mc.sharedMesh, out var m))
                                cut[mc.sharedMesh] = m = Cut(mc.sharedMesh, mc.transform.localToWorldMatrix, plane, add);
                            mc.sharedMesh = m;
                            break;
                        case BoxCollider box:
                            switch (CutBox(box, plane))
                            {
                                case 1: boxes++; break;
                                case 2: removed++; break;
                                case -1: log.Warn($"{trim.name}: box collider {box.name} is not perpendicular to the cut, kept"); break;
                            }
                            break;
                        default:
                            if (collider.bounds.min != collider.bounds.max) log.Warn($"{trim.name}: collider {collider.name} ({collider.GetType().Name}) not cut");
                            break;
                    }
                }
                log.Info($"Map fix: {trim.name} cut at HPL {trim.normal}·p = {trim.distance}: {meshes} meshes, {boxes} boxes shortened, {removed} disabled");
            }
        }

        static void AlignFloorEmblem(GameObject go, Func<Mesh, Mesh> add, ImportLog log)
        {
            // The center disc uses the same atlas patch twice, rotated 180 degrees on the second half.
            // Reflect U on that half around the center of the straight edge in the atlas.
            const float radius = 2.745f;
            const float mirroredEdgeSum = 0.966504f; // 0.177955 + 0.788549 at the ends of the top edge
            foreach (var filter in go.GetComponentsInChildren<MeshFilter>(true))
            {
                var source = filter.sharedMesh;
                if (source == null || !source.isReadable) continue;
                var positions = source.vertices;
                var uv = source.uv;
                if (uv.Length != positions.Length) continue;

                var toRoot = go.transform.worldToLocalMatrix * filter.transform.localToWorldMatrix;
                var inHalf = new bool[positions.Length];
                for (int i = 0; i < positions.Length; i++)
                {
                    var p = toRoot.MultiplyPoint3x4(positions[i]);
                    inHalf[i] = p.z <= 0.001f && p.x * p.x + p.z * p.z < radius * radius;
                }

                var vertices = new HashSet<int>();
                var triangles = source.triangles;
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                    if (!inHalf[a] || !inHalf[b] || !inHalf[c]) continue;
                    vertices.Add(a);
                    vertices.Add(b);
                    vertices.Add(c);
                }
                if (vertices.Count == 0) continue;

                foreach (int i in vertices) uv[i].x = mirroredEdgeSum - uv[i].x;
                var mesh = UnityEngine.Object.Instantiate(source);
                mesh.name = source.name + "_aligned_emblem";
                mesh.uv = uv;
                mesh.RecalculateTangents();
                filter.sharedMesh = add(mesh);
                log.Info($"Map fix: aligned the center floor emblem ({vertices.Count} vertices)");
            }
        }

        /// <summary>0 untouched, 1 shortened, 2 disabled (all on the cut side), −1 not perpendicular to an axis.</summary>
        static int CutBox(BoxCollider box, Plane world)
        {
            var m = box.transform.localToWorldMatrix;
            // dot(n, A·p + t) ≥ −d  ⇔  dot(Aᵀ·n, p) ≥ −d − dot(n, t)
            Vector3 n = m.transpose.MultiplyVector(world.normal);
            float limit = -world.distance - Vector3.Dot(world.normal, (Vector3)m.GetColumn(3));
            int axis = Mathf.Abs(n.x) >= Mathf.Abs(n.y) ? (Mathf.Abs(n.x) >= Mathf.Abs(n.z) ? 0 : 2) : (Mathf.Abs(n.y) >= Mathf.Abs(n.z) ? 1 : 2);
            float along = n[axis];
            if (Mathf.Abs(along) < 0.999f * n.magnitude) return -1;
            float bound = limit / along;
            float min = box.center[axis] - box.size[axis] * 0.5f, max = box.center[axis] + box.size[axis] * 0.5f;
            if (along > 0f) min = Mathf.Max(min, bound); else max = Mathf.Min(max, bound);
            float oldSize = box.size[axis];
            if (max <= min)
            {
                box.enabled = false;
                return 2;
            }
            if (Mathf.Approximately(max - min, oldSize)) return 0;
            var center = box.center; center[axis] = (min + max) * 0.5f; box.center = center;
            var size = box.size; size[axis] = max - min; box.size = size;
            return 1;
        }

        /// <summary>The part of <paramref name="mesh"/> on the plane's positive side, or the mesh itself if nothing is cut.</summary>
        static Mesh Cut(Mesh mesh, Matrix4x4 toWorld, Plane world, Func<Mesh, Mesh> add)
        {
            var positions = mesh.vertices;
            var side = new float[positions.Length];
            bool any = false;
            for (int i = 0; i < positions.Length; i++)
            {
                side[i] = world.GetDistanceToPoint(toWorld.MultiplyPoint3x4(positions[i]));
                any |= side[i] < 0f;
            }
            if (!any) return mesh;

            var normals = mesh.normals;
            var tangents = mesh.tangents;
            var colors = mesh.colors;
            var uvs = new List<Vector4>[8];
            var dimensions = new int[8];
            for (int c = 0; c < 8; c++)
                if (mesh.HasVertexAttribute(VertexAttribute.TexCoord0 + c))
                {
                    mesh.GetUVs(c, uvs[c] = new List<Vector4>());
                    dimensions[c] = mesh.GetVertexAttributeDimension(VertexAttribute.TexCoord0 + c);
                }

            var outPositions = new List<Vector3>();
            var outNormals = new List<Vector3>();
            var outTangents = new List<Vector4>();
            var outColors = new List<Color>();
            var outUvs = new List<Vector4>[8];
            for (int c = 0; c < 8; c++) if (uvs[c] != null) outUvs[c] = new List<Vector4>();
            var kept = new Dictionary<int, int>();
            var edges = new Dictionary<(int, int), int>();

            int Keep(int i)
            {
                if (kept.TryGetValue(i, out int k)) return k;
                k = outPositions.Count;
                outPositions.Add(positions[i]);
                if (normals.Length > 0) outNormals.Add(normals[i]);
                if (tangents.Length > 0) outTangents.Add(tangents[i]);
                if (colors.Length > 0) outColors.Add(colors[i]);
                for (int c = 0; c < 8; c++) outUvs[c]?.Add(uvs[c][i]);
                kept[i] = k;
                return k;
            }

            int Edge(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                if (edges.TryGetValue(key, out int k)) return k;
                float t = side[key.Item1] / (side[key.Item1] - side[key.Item2]);
                int i = key.Item1, j = key.Item2;
                k = outPositions.Count;
                outPositions.Add(Vector3.Lerp(positions[i], positions[j], t));
                if (normals.Length > 0) outNormals.Add(Vector3.Lerp(normals[i], normals[j], t).normalized);
                if (tangents.Length > 0)
                {
                    Vector3 tangent = Vector3.Lerp(tangents[i], tangents[j], t).normalized;
                    outTangents.Add(new Vector4(tangent.x, tangent.y, tangent.z, tangents[i].w));
                }
                if (colors.Length > 0) outColors.Add(Color.Lerp(colors[i], colors[j], t));
                for (int c = 0; c < 8; c++) outUvs[c]?.Add(Vector4.Lerp(uvs[c][i], uvs[c][j], t));
                edges[key] = k;
                return k;
            }

            var subMeshes = new List<int>[mesh.subMeshCount];
            var polygon = new List<int>(4);
            for (int s = 0; s < mesh.subMeshCount; s++)
            {
                var triangles = mesh.GetTriangles(s);
                var output = subMeshes[s] = new List<int>();
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    // Sutherland–Hodgman against one plane: the kept polygon in the triangle's winding.
                    polygon.Clear();
                    for (int e = 0; e < 3; e++)
                    {
                        int a = triangles[t + e], b = triangles[t + (e + 1) % 3];
                        bool inA = side[a] >= 0f, inB = side[b] >= 0f;
                        if (inA) polygon.Add(Keep(a));
                        if (inA != inB) polygon.Add(Edge(a, b));
                    }
                    for (int p = 1; p + 1 < polygon.Count; p++)
                    {
                        output.Add(polygon[0]);
                        output.Add(polygon[p]);
                        output.Add(polygon[p + 1]);
                    }
                }
            }

            var result = new Mesh { name = mesh.name + " (cut)" };
            if (outPositions.Count > 65535) result.indexFormat = IndexFormat.UInt32;
            result.SetVertices(outPositions);
            if (outNormals.Count > 0) result.SetNormals(outNormals);
            if (outTangents.Count > 0) result.SetTangents(outTangents);
            if (outColors.Count > 0) result.SetColors(outColors);
            for (int c = 0; c < 8; c++)
            {
                if (outUvs[c] == null) continue;
                // The same channel sizes as the source (Vector4 lists would make every channel 4 wide).
                if (dimensions[c] == 2) result.SetUVs(c, outUvs[c].ConvertAll(v => (Vector2)v));
                else if (dimensions[c] == 3) result.SetUVs(c, outUvs[c].ConvertAll(v => (Vector3)v));
                else result.SetUVs(c, outUvs[c]);
            }
            result.subMeshCount = subMeshes.Length;
            for (int s = 0; s < subMeshes.Length; s++) result.SetTriangles(subMeshes[s], s, false);
            result.RecalculateBounds();
            return add(result);
        }
    }
}
