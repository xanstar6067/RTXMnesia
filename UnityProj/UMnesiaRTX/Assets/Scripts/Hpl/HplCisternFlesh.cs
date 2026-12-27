using System;
using UnityEngine;

namespace RTXMnesia.Hpl
{
    /// <summary>Visual mesh pairs for the flat flesh props in the Cistern.</summary>
    public sealed class HplCisternFlesh : ScriptableObject
    {
        public const string MapPath = "maps/main/ch02/18_cistern.map";
        public const string SceneName = "18_cistern";
        public const string ResourceName = "HplCisternFlesh";

        [Serializable]
        public struct MeshPair
        {
            public Mesh classic;
            public Mesh detailed;
        }

        public MeshPair[] meshes;

        static HplCisternFlesh s_catalog;

        public static void Apply(Renderer renderer, bool enhanced)
        {
            if (renderer.gameObject.scene.name != SceneName || renderer is not MeshRenderer ||
                renderer.isPartOfStaticBatch || !renderer.TryGetComponent<MeshFilter>(out var filter)) return;
            if (!s_catalog)
            {
                if (!enhanced) return;
                s_catalog = Resources.Load<HplCisternFlesh>(ResourceName);
            }
            if (!s_catalog || s_catalog.meshes == null) return;
            foreach (var pair in s_catalog.meshes)
            {
                if (filter.sharedMesh != (enhanced ? pair.classic : pair.detailed)) continue;
                filter.sharedMesh = enhanced ? pair.detailed : pair.classic;
                break;
            }
        }
    }
}
