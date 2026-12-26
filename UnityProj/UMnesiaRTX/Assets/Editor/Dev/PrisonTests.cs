using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEditor.SceneManagement;
using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.Importer;
using RTXMnesia.Player;
using RTXMnesia.Props;
using RTXMnesia.World;

namespace RTXMnesia.EditorDev
{
    public static class PrisonTests
    {
        /// <summary>
        /// Bug report 2026-12-25: the locked prison_section_static_1 (15_prison_north) creaked like an opening door.
        /// The creak was the move sound of the padlock's hinge: pressed past its 2° closed limit into the gate's
        /// latch, the body fell into a two-step solver cycle (HplJoint.DampHingeLimitJitter). Two checks: pushing
        /// the locked gate with the InteractSwingDoor PID stays under the joint's move-sound threshold, and a body
        /// placed in the trap (past the limit, into the latch, with speed) settles without ever starting the creak.
        /// Batch: -executeMethod RTXMnesia.EditorDev.PrisonTests.LockedDoorBatch
        /// </summary>
        public static void LockedDoorBatch()
        {
            AudioListener.volume = 0;
            var simulationMode = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            try
            {
                var (map, _) = CritterTests.Open(null);
                if (map.sound == null || map.sound.Silent)
                    throw new System.InvalidOperationException("Joint sound simulation is disabled");
                var door = (PropSwingDoor)map.GetEntityByName("prison_section_static_1");
                if (door == null || !door.Locked || !door.Closed)
                    throw new System.InvalidOperationException($"door state: {(door == null ? "null" : $"locked={door.Locked} closed={door.Closed}")}");
                var joint = door.Joints.First(j => j.Type == HplJointType.Hinge && !j.Child.IsStatic);
                var body = joint.Child;
                var data = door.GetMoveBaseData();
                float minMoveSpeed = joint.Data.minMoveSpeed;

                // The InteractSwingDoor PID push of a wiggling mouse, both directions; the creak needs 4 steps
                // above minMoveSpeed (HplJoint.UpdateSound).
                body.Gravity = false; // PlayerStateInteractRotateBase.OnEnterState
                var pid = new HplPid(10f, 0f, 1f, 10);
                float rotSpeed = 0f;
                foreach (float dir in new[] { 1f, -1f })
                {
                    rotSpeed = 0f;
                    int run = 0, maxRun = 0;
                    float maxAngle = 0f;
                    for (int i = 0; i < 180; i++)
                    {
                        float dt = Time.fixedDeltaTime;
                        rotSpeed = Mathf.Clamp(rotSpeed + dir * 3000f * data.moveSpeedFactor * dt, -data.moveMaxSpeed, data.moveMaxSpeed);
                        Vector3 pin = joint.HplPinDir;
                        Vector3 hingeVel = pin * Vector3.Dot(pin, body.HplAngularVelocity);
                        Vector3 torque = pid.Output(pin * rotSpeed - hingeVel, dt);
                        torque = HplMatrix.Mul3x3(body.HplInertiaMatrix, torque);
                        torque = HplMatrix.Vector3MaxLength(torque, 10000f); // MoveMaxForce, game.cfg
                        body.AddTorqueHpl(torque);
                        map.Step(dt);
                        if (body.AngularVelocity.magnitude > minMoveSpeed) run++;
                        else run = 0;
                        maxRun = Mathf.Max(maxRun, run);
                        maxAngle = Mathf.Max(maxAngle, Mathf.Abs(joint.GetAngle()) * Mathf.Rad2Deg);
                    }
                    if (maxRun >= 4)
                        throw new System.InvalidOperationException($"locked gate push dir {dir:+0;-0} creaks: {maxRun} steps above {minMoveSpeed}, angle {maxAngle:0.00}°");
                }
                body.Gravity = true;
                Debug.Log("PASS locked gate push is silent");

                // The trap of the report's save: the padlock past its closed limit, deep in the gate latch, moving.
                var padlockJoint = map.PhysicsWorld.Joints.First(j => j.Name == "padlock_1_HingeJoint_1");
                var padlock = padlockJoint.Child;
                for (int i = 0; i < 60; i++) map.Step(Time.fixedDeltaTime);
                Quaternion intoTrap = Quaternion.AngleAxis(2.4f * Mathf.Rad2Deg, padlockJoint.PinDir);
                Vector3 pivot = padlockJoint.PivotPoint;
                padlock.SetPose(pivot + intoTrap * (padlock.Position - pivot), intoTrap * padlock.Rotation);
                padlock.AngularVelocity = padlockJoint.PinDir * 0.5f;
                for (int i = 0; i < 300; i++)
                {
                    map.Step(Time.fixedDeltaTime);
                    foreach (var s in map.sound.SoundEntities)
                        if (s.Name == "MoveSound" && (s.Position - padlockJoint.PivotPoint).sqrMagnitude < 0.01f)
                            throw new System.InvalidOperationException($"padlock creaks at step {i} of the trap cycle");
                }
                if (!padlock.Rigidbody.IsSleeping())
                    throw new System.InvalidOperationException($"padlock never settles in the trap: ω {padlock.AngularVelocity.magnitude:0.000}");
                Debug.Log("PASS padlock trap settles silent");
            }
            finally { Physics.simulationMode = simulationMode; }
        }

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

        public static void StairsBatch()
        {
            AudioListener.volume = 0f;
            string[] paths =
            {
                "dungeonbase/dungeonbase",
                "dungeonbase/special/destroyed_elevator_portal",
                "castlebase/wall/door_frame_elevator",
                "castlebase/stairs/castlebase_stairs",
                "castlebase/stairs/castlebase_stairs_worn",
                "dungeonbase/stairs/stairs_metal_spiral",
                "mansionbase/stairs/mansionbase_stairs",
                "cellarbase/stairs/cellarbase_stone_stairs",
                "cellarbase/cellarbase_details",
                "cellarbase/cellarbase_wood_beams",
                "cisternbase/cisternbase"
            };
            if (System.Environment.GetCommandLineArgs().Contains("-reimportStairMaterials"))
                MaterialConverter.ConvertMaterials(paths.Select(p => Path.Combine(AmnesiaPaths.SourceRoot, "static_objects", p + ".mat")).ToArray(),
                    false, "Stair materials");

            var scene = EditorSceneManager.OpenScene("Assets/AmnesiaImported/Levels/maps/main/ch02/15_prison_north.unity");
            var stair = GameObject.Find("stairs_default_10").GetComponentInChildren<MeshRenderer>();
            var prisonAtlas = AssetDatabase.LoadAssetAtPath<Material>(AmnesiaPaths.MaterialsRoot + "/static_objects/dungeonbase/dungeonbase.mat");
            if (prisonAtlas == null || stair.sharedMaterial != prisonAtlas)
                throw new System.InvalidOperationException("The staircase from the report does not use the expected dungeon atlas");

            foreach (string path in paths)
            {
                var classic = AssetDatabase.LoadAssetAtPath<Material>(AmnesiaPaths.MaterialsRoot + "/static_objects/" + path + ".mat");
                var enhanced = HplEnhancedTextures.ResolveMaterial(classic, true);
                foreach (var material in new[] { classic, enhanced })
                    if (material == null || material.GetFloat("_DisplacementMode") != 0f ||
                        material.IsKeywordEnabled("_PIXEL_DISPLACEMENT") || !material.GetTexture("_NormalMap"))
                        throw new System.InvalidOperationException($"Unexpected stair material: {path} ({material})");
            }
            foreach (bool enhanced in new[] { true, false })
            {
                HplEnhancedTextures.ApplyScene(scene, enhanced);
                var material = stair.sharedMaterial;
                if ((material == prisonAtlas) == enhanced ||
                    HplEnhancedRelief.SurfaceMaterial(material) != HplEnhancedTextures.ResolveMaterial(prisonAtlas, enhanced) ||
                    material.IsKeywordEnabled("_PIXEL_DISPLACEMENT"))
                    throw new System.InvalidOperationException($"The staircase material did not switch: enhanced={enhanced}");
            }
            HplEnhancedTextures.Shutdown();
            Debug.Log($"PASS {paths.Length} stair materials and the staircase from the report");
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
