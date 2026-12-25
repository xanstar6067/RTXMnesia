using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor.SceneManagement;
using UnityEngine;
using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.Importer;
using RTXMnesia.Player;
using RTXMnesia.Props;
using RTXMnesia.ScriptApi;

namespace RTXMnesia.EditorDev
{
    public static class ElevatorTests
    {
        public static void RunBatch()
        {
            float volume = AudioListener.volume;
            var simulationMode = Physics.simulationMode;
            AudioListener.volume = 0f;
            Physics.simulationMode = SimulationMode.Script;
            try
            {
                CheckDeparture(0f);
                CheckDeparture(75f);
            }
            finally
            {
                Physics.simulationMode = simulationMode;
                AudioListener.volume = volume;
            }
        }

        static void CheckDeparture(float gateAngle)
        {
            string path = Path.Combine(AmnesiaPaths.SourceRoot, "maps/main/ch01/09_back_hall.map");
            EditorSceneManager.OpenScene(LevelConverter.ScenePathFor(path), OpenSceneMode.Single);
            HplMath.Seed(1);
            HplGame.SetGlobalVar("ElevatorMachineRunning", "1");
            var player = UnityEngine.Object.FindAnyObjectByType<AmnesiaPlayer>();
            player.readDevices = false;
            Physics.SyncTransforms();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            typeof(AmnesiaPlayer).GetMethod("Awake", flags).Invoke(player, null);
            typeof(AmnesiaPlayer).GetMethod("Start", flags).Invoke(player, null);
            var map = UnityEngine.Object.FindAnyObjectByType<HplMap>();
            map.disableAutoSaves = true;
            map.Build();
            map.Begin();
            if (map.sound == null || map.sound.Silent)
                throw new InvalidOperationException("Elevator sound simulation is disabled");

            var door = (PropSwingDoor)map.GetEntityByName("elevator_door_1");
            var lever = (PropLever)map.GetEntityByName("elevator_lever_1");
            var hinges = door.Joints.ToArray();
            if (door.Locked || lever.StuckState != 0 || hinges.Length != 2)
                throw new InvalidOperationException("Unexpected gate or lever state before departure");

            var leverHinge = lever.Joints.Single();
            SetHingePose(hinges[0], gateAngle * Mathf.Deg2Rad);
            // Put the freed lever inside its lower end zone so the real state callback starts the elevator.
            SetHingePose(leverHinge, leverHinge.MinAngle + 0.02f);

            bool activated = false, startedMoving = false;
            var gateSounds = new HashSet<int>();
            // Stop after the departure fade starts, just before the map load.
            for (int step = 0; step < 205; step++)
            {
                map.Step(Time.fixedDeltaTime);
                foreach (var sound in map.sound.SoundEntities)
                {
                    if (sound.Data.name == "14_elevator_activate") activated = true;
                    if (sound.Data.name == "elevator_move_normal") startedMoving = true;
                    // A half-open leaf can sound once while closing. Neither leaf should keep rattling.
                    if (sound.Data.name is not ("elevator_gate_open" or "elevator_gate_close" or "elevator_gate_move")
                        || sound.Volume <= 0.01f || !gateSounds.Add(sound.CreationId)) continue;
                    if (step >= 30 || gateSounds.Count > (gateAngle == 0f ? 0 : 2))
                        throw new InvalidOperationException($"Gate at {gateAngle}° rattles at step {step}: {sound.Data.name}");
                }
            }

            if (!door.Locked || lever.StuckState != -1 || !activated || !startedMoving || player.active)
                throw new InvalidOperationException($"Departure from {gateAngle}° did not play its sounds and begin the transition");
            foreach (var hinge in hinges)
                if (Mathf.Abs(hinge.GetAngle()) > 2.2f * Mathf.Deg2Rad ||
                    hinge.Child.AngularVelocity.sqrMagnitude > 0.01f || hinge.Child.LinearVelocity.sqrMagnitude > 0.01f)
                    throw new InvalidOperationException($"{hinge.Name} did not settle at the locked stop from {gateAngle}°");
            Debug.Log($"PASS elevator departure from {gateAngle}°: {gateSounds.Count} gate sounds, gate settled, activation and movement sounds played, transition started");
        }

        static void SetHingePose(HplJoint hinge, float angle)
        {
            var body = hinge.Child;
            Vector3 pivot = hinge.PivotPoint;
            var rotation = Quaternion.AngleAxis((angle - hinge.GetAngle()) * Mathf.Rad2Deg, hinge.PinDir);
            body.SetPose(pivot + rotation * (body.Position - pivot), rotation * body.Rotation);
            body.WakeUp();
        }
    }
}
