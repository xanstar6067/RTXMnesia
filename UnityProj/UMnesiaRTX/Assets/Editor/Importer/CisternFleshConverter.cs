using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using RTXMnesia.Hpl;
using UnityEditor;
using UnityEngine;

namespace RTXMnesia.Importer
{
    static class CisternFleshConverter
    {
        const string Models = "static_objects/spiderdetails";
        const string AssetRoot = "Assets/AmnesiaImported/Resources";
        const int Segments = 80;

        [MenuItem("Tools/RTXMnesia/Import/Enhanced relief: Cistern flesh")]
        public static void ConvertBatch()
        {
            string source = Path.Combine(AmnesiaPaths.SourceRoot, Models);
            var alpha = ImageLoader.Load(Path.Combine(source, "spiderdetails.dds"));
            var distances = InteriorDistance(alpha);
            string path = AssetRoot + "/" + HplCisternFlesh.ResourceName + ".asset";
            var catalog = AssetDatabase.LoadAssetAtPath<HplCisternFlesh>(path);
            if (!catalog)
            {
                if (!AssetDatabase.IsValidFolder(AssetRoot))
                    AssetDatabase.CreateFolder("Assets/AmnesiaImported", "Resources");
                catalog = ScriptableObject.CreateInstance<HplCisternFlesh>();
                AssetDatabase.CreateAsset(catalog, path);
            }

            var previousMeshes = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().ToArray();
            var pairs = new List<HplCisternFlesh.MeshPair>();
            foreach (string model in new[] { "net_3way_flat", "net_6way_flat" })
            {
                string prefabPath = ModelConverter.AssetPathFor(Path.Combine(source, model + ".dae"));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (!prefab) throw new InvalidOperationException("Import the Cistern models first: " + prefabPath);
                foreach (var filter in prefab.GetComponentsInChildren<MeshFilter>(true))
                {
                    var original = filter.sharedMesh;
                    string name = model + "_" + filter.name;
                    var variant = BuildMesh(original, distances, alpha.Width, alpha.Height, name);
                    var mesh = previousMeshes.FirstOrDefault(m => m.name == name);
                    if (mesh)
                    {
                        EditorUtility.CopySerialized(variant, mesh);
                        UnityEngine.Object.DestroyImmediate(variant);
                        EditorUtility.SetDirty(mesh);
                    }
                    else
                    {
                        mesh = variant;
                        AssetDatabase.AddObjectToAsset(mesh, catalog);
                    }
                    pairs.Add(new HplCisternFlesh.MeshPair { classic = original, detailed = mesh });
                }
            }
            catalog.meshes = pairs.ToArray();
            EditorUtility.SetDirty(catalog);
            AssetDatabase.SaveAssets();
            Debug.Log($"[Cistern flesh] Prepared {pairs.Count} visual mesh variants.");
        }

        // Approximate distance in atlas pixels to the alpha cutout, using straight and diagonal neighbours.
        // The middle of a broad strand stands proud, while both sides meet at the edge of its silhouette.
        static float[] InteriorDistance(DdsDecoder.Image atlas)
        {
            int width = atlas.Width, height = atlas.Height;
            var distance = new float[width * height];
            var pixels = atlas.Faces[0];
            for (int i = 0; i < distance.Length; i++)
                distance[i] = pixels[i].a >= 128 ? width + height : 0f;

            const float diagonal = 1.414214f;
            for (int step = 1; step >= -1; step -= 2)
            {
                int firstX = step > 0 ? 0 : width - 1;
                int firstY = step > 0 ? 0 : height - 1;
                for (int y = firstY; y >= 0 && y < height; y += step)
                for (int x = firstX; x >= 0 && x < width; x += step)
                {
                    int i = y * width + x;
                    float nearest = Mathf.Min(distance[i], Mathf.Min(At(x - step, y), At(x, y - step)) + 1f);
                    nearest = Mathf.Min(nearest, Mathf.Min(At(x - step, y - step), At(x + step, y - step)) + diagonal);
                    distance[i] = nearest;
                }
            }
            return distance;

            float At(int x, int y) => x >= 0 && x < width && y >= 0 && y < height ? distance[y * width + x] : 0f;
        }

        static Mesh BuildMesh(Mesh original, float[] distances, int width, int height, string name)
        {
            var points = original.vertices;
            var uv = original.uv;
            var normals = original.normals;
            var indices = original.triangles;
            var vertices = new List<Vector3>();
            var smoothNormals = new List<Vector3>();
            var texcoords = new List<Vector2>();
            var triangles = new List<int>();
            float maxDepth = original.bounds.size.magnitude * 0.035f;
            const float step = 1f / Segments;
            for (int t = 0; t < indices.Length; t += 3)
            {
                int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
                Vector3 edgeU = points[i1] - points[i0], edgeV = points[i2] - points[i0];
                Vector2 uvU = uv[i1] - uv[i0], uvV = uv[i2] - uv[i0];
                float atlasArea = Mathf.Abs(uvU.x * uvV.y - uvU.y * uvV.x) * width * height;
                float pixelSize = atlasArea > 0f ? Mathf.Sqrt(Vector3.Cross(edgeU, edgeV).magnitude / atlasArea) : 0f;
                int start = vertices.Count;
                for (int row = 0; row <= Segments; row++)
                for (int col = 0; col <= Segments - row; col++)
                {
                    float u = col * step, v = row * step;
                    Vector2 sample = uv[i0] + uvU * u + uvV * v;
                    Vector3 flatNormal = (normals[i0] * (1f - u - v) + normals[i1] * u + normals[i2] * v).normalized;
                    float depth = Depth(sample);
                    vertices.Add(points[i0] + edgeU * u + edgeV * v + flatNormal * depth);
                    texcoords.Add(sample);

                    // Differentiate the same height field across the source triangle, including its UV orientation.
                    const float normalStep = step * 0.5f;
                    float du = (Depth(sample + uvU * normalStep) - Depth(sample - uvU * normalStep)) / (2f * normalStep);
                    float dv = (Depth(sample + uvV * normalStep) - Depth(sample - uvV * normalStep)) / (2f * normalStep);
                    var curvedNormal = Vector3.Cross(edgeU + flatNormal * du, edgeV + flatNormal * dv).normalized;
                    smoothNormals.Add(Vector3.Dot(curvedNormal, flatNormal) < 0f ? -curvedNormal : curvedNormal);

                    if (row + col == Segments) continue;
                    int index = start + row * (Segments + 1) - row * (row - 1) / 2 + col;
                    int nextRow = index + Segments + 1 - row;
                    AddTriangle(index, index + 1, nextRow);
                    if (row + col + 1 < Segments) AddTriangle(index + 1, nextRow + 1, nextRow);
                }

                float Depth(Vector2 sample)
                {
                    float x = Mathf.Clamp(sample.x * width - 0.5f, 0f, width - 1f);
                    float y = Mathf.Clamp((1f - sample.y) * height - 0.5f, 0f, height - 1f);
                    int x0 = (int)x, y0 = (int)y;
                    int x1 = Mathf.Min(x0 + 1, width - 1), y1 = Mathf.Min(y0 + 1, height - 1);
                    float a = Mathf.Lerp(distances[y0 * width + x0], distances[y0 * width + x1], x - x0);
                    float b = Mathf.Lerp(distances[y1 * width + x0], distances[y1 * width + x1], x - x0);
                    float inside = Mathf.Max(0f, Mathf.Lerp(a, b, y - y0) - 0.5f);
                    float d = inside * pixelSize;
                    // Keep the first few pixels near the cutout flat enough to avoid a serrated rim.
                    return Mathf.SmoothStep(0f, 1f, inside / 4f) * maxDepth * d / (d + maxDepth);
                }
            }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(vertices);
            mesh.SetNormals(smoothNormals);
            mesh.SetUVs(0, texcoords);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateTangents();
            return mesh;

            void AddTriangle(int a, int b, int c)
            {
                triangles.Add(a);
                triangles.Add(b);
                triangles.Add(c);
            }
        }
    }
}
