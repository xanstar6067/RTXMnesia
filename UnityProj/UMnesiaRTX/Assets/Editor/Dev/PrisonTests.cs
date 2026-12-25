using UnityEngine;
using UnityEditor.SceneManagement;
using RTXMnesia.Player;

namespace RTXMnesia.EditorDev
{
    public static class PrisonTests
    {
        static void CheckWall()
        {
            EditorSceneManager.OpenScene("Assets/AmnesiaImported/Levels/maps/main/ch02/15_prison_south.unity");
            foreach (string part in new[] { "wall_default_short_45", "wall_door_way_7" })
            {
                var renderer = GameObject.Find(part).GetComponentInChildren<MeshRenderer>();
                var classic = renderer.sharedMaterial;
                foreach (bool enhanced in new[] { false, true, false })
                {
                    Hpl.HplEnhancedTextures.Apply(renderer, enhanced);
                    var material = renderer.sharedMaterial;
                    if ((material == classic) == enhanced || material.IsKeywordEnabled("_PIXEL_DISPLACEMENT") ||
                        material.GetFloat("_DisplacementMode") != 0 || !material.GetTexture("_NormalMap"))
                        throw new System.InvalidOperationException($"Unexpected wall material on {part}: {material}, enhanced={enhanced}");
                }
            }
            Debug.Log("PASS prison wall materials");
            Hpl.HplEnhancedTextures.Shutdown();
        }

        public static void RunBatch()
        {
            AudioListener.volume = 0;
            CheckWall();
            var (_, player) = CritterTests.Open(null);
            var b = player.Body;
            b.SetActiveSize(1);
            Physics.SyncTransforms();
            var cfg = player.gameConfig;
            const string normal = "Player_Movement_Normal";
            b.SetMaxPositiveMoveSpeed(CharDir.Forward, cfg.GetFloat(normal, "MaxForwardSpeed") * cfg.GetFloat(normal, "CrouchForwardMul"));
            foreach (var start in new[] { new Vector3(-61.333f, 0.078f, 53.391f), new Vector3(-61.285f, 0.254f, 46.921f) })
            {
                b.StopMovement();
                b.SetMoveAcc(CharDir.Forward, cfg.GetFloat("Player_Movement_Default", "ForwardAcc"));
                b.SetFeetPosition(start);
                b.Yaw = 0;
                // Follow the bend up to the loose rocks blocking the exit.
                for (int i = 0; i < 1200 && b.FeetPosition.x <= -53f; i++)
                {
                    if (b.FeetPosition.z >= 62.75f) b.Yaw = 1.15f;
                    if (b.FeetPosition.z >= 64.15f) b.Yaw = Mathf.PI / 2;
                    b.Move(CharDir.Forward, 1);
                    b.Step(Time.fixedDeltaTime);
                }
                if (b.FeetPosition.x <= -53f || b.FeetPosition.y < -1f)
                    throw new System.InvalidOperationException($"Blocked at {b.FeetPosition} from {start}");
                Debug.Log($"PASS prison tunnel from {start} to {b.FeetPosition}");
            }
        }
    }
}
