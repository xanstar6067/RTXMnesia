using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace RTXMnesia.EditorDev
{
    // Run in a separate editor process. The build processor changes only the in-memory scene.
    public static class RendererAudit
    {
        public static void RunBatch()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch mode only");
            var paths = Directory.GetFiles("Assets/AmnesiaImported/Levels", "*.unity", SearchOption.AllDirectories);
            if (paths.Length == 0) throw new InvalidOperationException("No imported levels");
            using var log = new StreamWriter("Logs/RendererAudit.txt");
            var processor = new Importer.RayTracingExclusionProcessor();
            int total = 0, before = 0, after = 0, blood = 0, duplicates = 0, invalid = 0, collapsed = 0;
            foreach (string path in paths.OrderBy(p => p))
            {
                var scene = EditorSceneManager.OpenScene(path.Replace('\\', '/'), OpenSceneMode.Single);
                var renderers = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Renderer>(true))
                    .Where(r => r is MeshRenderer || r is SkinnedMeshRenderer).ToArray();
                var seen = new Dictionary<(Mesh, Matrix4x4, Material), Renderer>();
                var checkedMeshes = new HashSet<Mesh>();
                log.WriteLine($"{scene.name} meshes={renderers.Length}");
                total += renderers.Length;
                foreach (var r in renderers)
                    if (Singular(r)) { before++; log.WriteLine($"  input {Describe(r)}"); }
                processor.OnProcessScene(scene, null);
                foreach (var r in renderers)
                {
                    if (Singular(r))
                    {
                        after++;
                        if (r.transform.lossyScale.sqrMagnitude == 0) collapsed++;
                        log.WriteLine($"  output {Describe(r)}");
                    }
                    var mesh = r is SkinnedMeshRenderer skin ? skin.sharedMesh : r.GetComponent<MeshFilter>()?.sharedMesh;
                    if (mesh == null) continue;
                    if (checkedMeshes.Add(mesh) && mesh.HasVertexAttribute(VertexAttribute.Normal))
                    {
                        int triangles = BadNormalTriangles(mesh);
                        if (triangles > 0)
                        {
                            invalid++;
                            log.WriteLine($"  invalid normals on {triangles} triangles {Describe(r)}");
                        }
                    }
                    if (r.sharedMaterials.Any(m => m != null && (m.name.Contains("blood", StringComparison.OrdinalIgnoreCase) ||
                        m.name.Contains("trail_amnesia", StringComparison.OrdinalIgnoreCase)))) blood++;
                    var mat = r.sharedMaterial;
                    if (mat == null) continue;
                    if (mat.renderQueue < 3000 || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    var key = (mesh, r.transform.localToWorldMatrix, mat);
                    if (seen.TryGetValue(key, out var other))
                    {
                        duplicates++;
                        log.WriteLine($"  transparent overlap {Describe(r)} with {Describe(other)}");
                    }
                    else seen.Add(key, r);
                }
                log.Flush();
            }
            log.WriteLine($"Scenes={paths.Length} renderers={total} blood/trail={blood} singular={before}->{after} " +
                          $"fullyCollapsed={collapsed} invalidNormals={invalid} transparentOverlaps={duplicates}");
        }

        // Include non-readable imports. Ignore unused vertices and triangles with no surface area.
        static int BadNormalTriangles(Mesh mesh)
        {
            using var data = MeshUtility.AcquireReadOnlyMeshData(mesh);
            var m = data[0];
            using var normals = new NativeArray<Vector3>(m.vertexCount, Allocator.Temp);
            m.GetNormals(normals);
            static bool Bad(Vector3 n) => !(n.sqrMagnitude > 0) || float.IsInfinity(n.sqrMagnitude);
            bool suspect = false;
            foreach (var n in normals)
                if (Bad(n)) { suspect = true; break; }
            if (!suspect) return 0;
            using var vertices = new NativeArray<Vector3>(m.vertexCount, Allocator.Temp);
            m.GetVertices(vertices);
            int count = 0;
            for (int sub = 0; sub < m.subMeshCount; sub++)
            {
                var part = m.GetSubMesh(sub);
                if (part.topology != MeshTopology.Triangles) continue;
                using var indices = new NativeArray<int>(part.indexCount, Allocator.Temp);
                m.GetIndices(indices, sub);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = indices[i], b = indices[i+1], c = indices[i+2];
                    if ((Bad(normals[a]) || Bad(normals[b]) || Bad(normals[c])) &&
                        Vector3.Cross(vertices[b] - vertices[a], vertices[c] - vertices[a]).sqrMagnitude > 0) count++;
                }
            }
            return count;
        }

        static bool Singular(Renderer r)
        {
            float determinant = r.transform.localToWorldMatrix.determinant;
            return determinant == 0 || float.IsNaN(determinant) || float.IsInfinity(determinant);
        }

        static string Describe(Renderer r) =>
            $"{AnimationUtility.CalculateTransformPath(r.transform, null)} material={r.sharedMaterial?.name} scale={r.transform.lossyScale:F6}";
    }
}
