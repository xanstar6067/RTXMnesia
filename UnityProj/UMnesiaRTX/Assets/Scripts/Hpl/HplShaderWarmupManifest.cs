using UnityEngine;
using UnityEngine.Rendering;

namespace RTXMnesia.Hpl
{
    /// <summary>Generated raster PSOs and their content revision. Lives under AmnesiaImported, never in git.</summary>
    public sealed class HplShaderWarmupManifest : ScriptableObject
    {
        public const string ResourceName = "HplShaderWarmup";
        public string revision;
        public GraphicsStateCollection collection;

        /// <summary>
        /// Use the loaded collection itself. Object.Instantiate serializes/clones this native object and crashes
        /// Unity 6000.6.10f1 players (Internal_CloneSingle, "Position out of bounds"). The caller does not own it.
        /// These setters only configure the in-memory instance, never the asset on disk.
        /// </summary>
        public GraphicsStateCollection CollectionForCurrentDevice()
        {
            if (collection == null) return null;
            collection.graphicsDeviceType = SystemInfo.graphicsDeviceType;
            collection.runtimePlatform = Application.platform;
            collection.qualityLevelName = QualitySettings.names[QualitySettings.GetQualityLevel()];
            return collection;
        }
    }
}
