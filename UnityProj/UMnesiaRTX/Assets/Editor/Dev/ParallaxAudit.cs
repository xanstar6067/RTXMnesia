using System.Collections.Generic;
using System.IO;
using RTXMnesia.Hpl;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    // Compare coincident edges in the imported scenes, including edges between different modules.
    public static class ParallaxAudit
    {
        struct Edge
        {
            public Vector2 a, b;
            public Vector3 normal;
            public MeshRenderer renderer;
        }

        public static void Run()
        {
            AudioListener.volume = 0;
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Run in batch mode only.");
            using var log = new StreamWriter("Logs/ParallaxAudit.tsv");
            foreach (var campaign in new[] { "main", "ptest" })
            foreach (var path in Directory.GetFiles("Assets/AmnesiaImported/Levels/maps/" + campaign, "*.unity", SearchOption.AllDirectories))
            {
                var scene = EditorSceneManager.OpenScene(path.Replace('\\','/'));
                var edges = new Dictionary<(Material, Vector3Int, Vector3Int), Edge>();
                int slots = 0;
                foreach (var root in scene.GetRootGameObjects())
                foreach (var r in root.GetComponentsInChildren<MeshRenderer>(true))
                {
                    if (!r.TryGetComponent<MeshFilter>(out var filter) || !filter.sharedMesh) continue;
                    var mesh = filter.sharedMesh;
                    var mats = r.sharedMaterials;
                    for (int i = 0; i < mats.Length && i < mesh.subMeshCount; i++)
                    {
                        if (!mats[i]) continue;
                        var enhanced = HplEnhancedTextures.ResolveMaterial(mats[i], true);
                        if (!enhanced || enhanced == mats[i] || !enhanced.HasProperty("_DisplacementMode")) continue;
                        if (enhanced.GetFloat("_DisplacementMode") != 2) continue;
                        var resource = HplEnhancedTextures.EnhancedName(mats[i]);
                        if (HplEnhancedRelief.Find(r, mesh, mats)?.slots[i].displaced == true) continue;
                        slots++;
                        var vertices = mesh.vertices;
                        var uv = mesh.uv;
                        if (uv.Length != vertices.Length) continue;
                        var tri = mesh.GetTriangles(i);
                        var matrix = r.localToWorldMatrix;
                        var scale = mats[i].GetTextureScale("_BaseColorMap");
                        var offset = mats[i].GetTextureOffset("_BaseColorMap");
                        for (int k = 0; k < tri.Length; k += 3)
                        {
                            var a = matrix.MultiplyPoint3x4(vertices[tri[k]]);
                            var b = matrix.MultiplyPoint3x4(vertices[tri[k+1]]);
                            var c = matrix.MultiplyPoint3x4(vertices[tri[k+2]]);
                            var normal = Vector3.Cross(b-a,c-a).normalized;
                            Check(a,b,tri[k],tri[k+1]);
                            Check(b,c,tri[k+1],tri[k+2]);
                            Check(c,a,tri[k+2],tri[k]);

                            void Check(Vector3 p, Vector3 q, int u, int v)
                            {
                                if ((p-q).sqrMagnitude < 0.0625f) return;
                                var x = Vector3Int.RoundToInt(p*1000);
                                var y = Vector3Int.RoundToInt(q*1000);
                                if (x.x > y.x || (x.x == y.x && (x.y > y.y || (x.y == y.y && x.z > y.z))))
                                {
                                    (x,y) = (y,x);
                                    (u,v) = (v,u);
                                }
                                var key = (mats[i],x,y);
                                var current = new Edge { a = uv[u]*scale + offset, b = uv[v]*scale + offset, normal = normal, renderer = r };
                                if (!edges.TryGetValue(key, out var other)) { edges.Add(key,current); return; }
                                if (Vector3.Dot(normal,other.normal) < 0.999f) return;
                                var d = current.a - other.a;
                                var shift = new Vector2(Mathf.Round(d.x),Mathf.Round(d.y));
                                if ((d-shift).sqrMagnitude < 1e-6f && (current.b-other.b-shift).sqrMagnitude < 1e-6f) return;
                                var mid = HplSpace.Position((p+q)*0.5f);
                                log.WriteLine($"{scene.name}\t{resource}\t{r.transform.parent?.name}\t{other.renderer.transform.parent?.name}\t{mid:F2}\t{HplSpace.Position(normal):F2}\t{(p-q).magnitude:F2}\t{d:F3}");
                            }
                        }
                    }
                }
                log.Flush();
                Debug.Log($"POM {scene.name} slots={slots}");
            }
        }
    }
}
