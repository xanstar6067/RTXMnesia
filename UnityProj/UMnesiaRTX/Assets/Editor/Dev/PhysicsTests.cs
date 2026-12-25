using System.Linq;
using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.ScriptApi;
using RTXMnesia.Importer;
using RTXMnesia.World;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RTXMnesia.EditorDev
{
    /// <summary>
    /// Joint checks on a synthetic scene (no game data): a hinge (HPL2 angle sign vs HingeJoint, limits [0°, 90°],
    /// closing to [0°, 2°]) and a slider (limits [0, 0.5]). Results in Logs/AmnesiaImport.log.
    /// Batch: -executeMethod RTXMnesia.EditorDev.PhysicsTests.RunBatch
    /// </summary>
    public static class PhysicsTests
    {
        public static void CheckDrawers()
        {
            if (!Application.isBatchMode) throw new System.InvalidOperationException("Batch only");
            AudioListener.volume = 0f;
            var mode = Physics.simulationMode;
            try
            {
                Physics.simulationMode = SimulationMode.Script;
                int contacts = 0;
                int moved = 0;
                foreach (var (scene, count) in new[]
                {
                    ("main/ch01/03_archives", 9), ("main/ch01/04_wine_cellar_lab", 1),
                    ("main/ch01/05_wine_cellar", 1), ("main/ch01/10_daniels_room", 5),
                    ("main/ch01/11_study", 3), ("main/ch02/19_morgue", 1),
                    ("main/ch02/21_torture_nave", 1), ("main/ch02/23_torture_transept", 1),
                    ("ptest/02_library", 1)
                })
                {
                    EditorSceneManager.OpenScene($"Assets/AmnesiaImported/Levels/maps/{scene}.unity");
                    var map = Object.FindAnyObjectByType<HplMap>();
                    map.runScript = false;
                    map.Build();
                    var furniture = map.Entities.OfType<HplProp>().Where(p =>
                        System.IO.Path.GetFileName(p.Component.file) is "chest_of_drawers_nice.ent" or
                            "chest_of_drawers_simple.ent" or "work_desk.ent" or "work_desk_worn.ent").ToArray();
                    if (furniture.Length != count || furniture.Any(p => p.Joints.Count != 3))
                        throw new System.Exception($"{scene}: unexpected drawer count ({furniture.Length} props)");
                    var drawers = furniture.SelectMany(p => p.Joints).ToArray();
                    Physics.SyncTransforms();
                    for (int i = 0; i < 20; i++)
                    {
                        foreach (var joint in drawers) joint.Child.LinearVelocity = joint.PinDir;
                        map.PhysicsWorld.Step(Time.fixedDeltaTime);
                    }
                    Physics.SyncTransforms();
                    var probe = new GameObject("Character probe").AddComponent<CapsuleCollider>();
                    foreach (var joint in drawers)
                    {
                        // Only the face-down chest in Archives may need a forced pose.
                        float travel = joint.GetDistance();
                        if (travel >= 0.1f) moved++;
                        else if (scene == "main/ch01/03_archives" && joint.Child.Name == "chest_of_drawers_nice_5_Body")
                        {
                            Debug.Log($"Drawer pose override: {scene} {joint.Child.Name}, travel {travel}, axis {joint.PinDir}");
                            joint.Child.Rigidbody.position += joint.PinDir * (joint.MaxDistance * 0.5f - travel);
                            Physics.SyncTransforms();
                        }
                        bool hit = false;
                        HplPhysics.CheckShapeWorldCollision(probe, joint.Child.Colliders[0].bounds.center,
                            Quaternion.identity, probe.bounds.extents, out _, (other, normal, depth) =>
                                hit |= joint.Child.Colliders.Contains(other));
                        if (!hit || !joint.Child.CollideCharacter || joint.GetDistance() < 0.1f)
                            throw new System.Exception($"{scene} {joint.Child.Name}: travel {joint.GetDistance()}, contact {hit}");
                        contacts++;
                    }
                }
                Debug.Log($"PASS: {contacts} extended drawer contacts, {moved} moved by physics");
            }
            finally { Physics.simulationMode = mode; }
        }

        public static void RunBatch()
        {
            var log = new ImportLog();
            var mode = Physics.simulationMode;
            Physics.simulationMode = SimulationMode.Script;
            try
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Hinge(log);
                Slider(log);
                CheckJitterAwayFromStops();
                // Before / after the joint-zero pose on activation.
                HplPhysicsWorld.JointZeroOnActivate = false;
                InactiveHinge(log, "[no zero pose] ");
                HplPhysicsWorld.JointZeroOnActivate = true;
                InactiveHinge(log, "");
            }
            finally
            {
                Physics.simulationMode = mode;
            }
            log.Save("Physics tests");
        }

        static (GameObject entity, AmnesiaBody body) Entity(string name, Vector3 position, Vector3 boxSize)
        {
            var entity = new GameObject(name);
            entity.transform.position = position;
            var bodyGo = new GameObject("Body");
            bodyGo.transform.SetParent(entity.transform, false);
            var body = bodyGo.AddComponent<AmnesiaBody>();
            body.mass = 2f;
            body.hasGravity = false;
            var shape = new GameObject("Shape");
            shape.transform.SetParent(bodyGo.transform, false);
            shape.AddComponent<BoxCollider>().size = boxSize;
            return (entity, body);
        }

        static void Run(HplPhysicsWorld world, int steps, System.Action perStep)
        {
            for (int i = 0; i < steps; i++)
            {
                perStep?.Invoke();
                world.Step(1f / 60f);
            }
        }

        static void CheckJitterAwayFromStops()
        {
            foreach (bool jointed in new[] { false, true })
            {
                string name = jointed ? "Hinge mid-travel" : "Free prop";
                var (entity, data) = Entity(name, Vector3.up, Vector3.one);
                if (jointed)
                {
                    var jointObject = new GameObject("Joint");
                    jointObject.transform.SetParent(entity.transform, false);
                    var hinge = jointObject.AddComponent<AmnesiaJoint>();
                    hinge.type = HplJointType.Hinge;
                    hinge.childBody = data;
                    hinge.pinDir = Vector3.up;
                    hinge.maxAngle = 90f * Mathf.Deg2Rad;
                }

                var world = new HplPhysicsWorld();
                var body = world.AddEntity(entity.transform, null, false).Single();
                if (jointed) body.SetPose(body.Position, Quaternion.AngleAxis(45f, Vector3.up));

                // Feed the same alternating output as a solver cycle while the body is free of a stop.
                Vector3 travel = Vector3.right * 2f;
                for (int step = 0; step < 12; step++)
                {
                    Vector3 spin = Vector3.up * (step % 2 == 0 ? 1f : -1f);
                    body.Rigidbody.WakeUp();
                    body.LinearVelocity = travel;
                    body.AngularVelocity = spin;
                    world.AfterSimulate(Time.fixedDeltaTime);
                    if (body.Rigidbody.IsSleeping() || body.LinearVelocity != travel || body.AngularVelocity != spin)
                        throw new System.InvalidOperationException($"{name}: unexpected damping at step {step}");
                }

                Object.DestroyImmediate(entity);
                Debug.Log($"PASS {name}: alternating spin preserves linear and angular velocity");
            }
        }

        static void Hinge(ImportLog log)
        {
            var (entity, body) = Entity("Door", new Vector3(0f, 1f, 0f), new Vector3(1f, 2f, 0.1f));
            var jointGo = new GameObject("Joint");
            jointGo.transform.SetParent(entity.transform, false);
            var data = jointGo.AddComponent<AmnesiaJoint>();
            data.type = HplJointType.Hinge;
            data.jointName = "Door_Hinge";
            data.childBody = body;
            data.pivot = new Vector3(-0.5f, 0f, 0f);
            data.pinDir = Vector3.up;
            data.minAngle = 0f;
            data.maxAngle = 90f * Mathf.Deg2Rad;

            var world = new HplPhysicsWorld();
            world.AddEntity(entity.transform, null, false);
            var joint = world.Joints[0];
            var pb = joint.Child;
            var hinge = (HingeJoint)joint.Joint;

            // A small free turn first: the sign relation of the two angles.
            hinge.useLimits = false;
            pb.Rigidbody.angularVelocity = Vector3.up * 0.5f;
            Run(world, 10, null);
            log.Info($"Hinge sign: HPL2 angle {joint.GetAngle() * Mathf.Rad2Deg:0.00}°, HingeJoint.angle {hinge.angle:0.00}° " +
                     $"(rotation +Y: AngleAxis sense) → {(Mathf.Sign(joint.GetAngle()) == Mathf.Sign(hinge.angle) ? "same sense (as ApplyLimits assumes)" : "OPPOSITE: fix ApplyLimits")}");

            // Back to 0 and limited.
            pb.SetPose(body.transform.parent.TransformPoint(Vector3.zero), Quaternion.identity);
            pb.Rigidbody.angularVelocity = Vector3.zero;
            joint.SetMaxAngle(1f);
            joint.SetMaxAngle(90f * Mathf.Deg2Rad);
            Vector3 pin = joint.PinDir;
            Run(world, 120, () => pb.AddTorque(pin * 20f));
            log.Info($"Hinge torque +pin 2 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ~90, max limit)");
            Run(world, 180, () => pb.AddTorque(-pin * 20f));
            log.Info($"Hinge torque -pin 3 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ~0, min limit)");
            joint.SetMaxAngle(2f * Mathf.Deg2Rad);
            Run(world, 120, () => pb.AddTorque(pin * 20f));
            log.Info($"Hinge closed [0°, 2°], torque +pin 2 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ≤ 2)");

            // Soft limit past ±180°: [-360°, 120°] behaves as max 120°.
            joint.SetMinAngle(-2f * Mathf.PI);
            joint.SetMaxAngle(120f * Mathf.Deg2Rad);
            Run(world, 180, () => pb.AddTorque(pin * 20f));
            log.Info($"Hinge soft limit 120°, torque +pin 3 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ~120)");
            Object.DestroyImmediate(entity);
        }

        /// <summary>
        /// PhysX takes the relative pose of the bodies when the joint is created (on activation) as angle 0: a door
        /// opened while its entity is off (OpenAmount, 03_archives mansion_8) or switched off and on while open must
        /// still have HingeJoint.angle == GetAngle() and close to 0.
        /// </summary>
        static void InactiveHinge(ImportLog log, string tag)
        {
            var (entity, body) = Entity("InactiveDoor", new Vector3(10f, 1f, 0f), new Vector3(1f, 2f, 0.1f));
            var jointGo = new GameObject("Joint");
            jointGo.transform.SetParent(entity.transform, false);
            var data = jointGo.AddComponent<AmnesiaJoint>();
            data.type = HplJointType.Hinge;
            data.jointName = "InactiveDoor_Hinge";
            data.childBody = body;
            data.pivot = new Vector3(-0.5f, 0f, 0f);
            data.pinDir = Vector3.up;
            data.minAngle = 0f;
            data.maxAngle = 90f * Mathf.Deg2Rad;
            entity.SetActive(false);

            var world = new HplPhysicsWorld();
            var bodies = world.AddEntity(entity.transform, null, false);
            var joint = world.Joints[0];
            var pb = joint.Child;
            var hinge = (HingeJoint)joint.Joint;
            Vector3 pin = joint.PinDir;

            void Open(float amount)
            {
                Quaternion rotation = Quaternion.AngleAxis(joint.MaxAngle * amount * Mathf.Rad2Deg, joint.PinDir);
                Vector3 pivot = joint.PivotPoint;
                pb.SetPose(pivot + rotation * (pb.Position - pivot), rotation * pb.Rotation);
            }

            void Check(string label)
            {
                float before = joint.GetAngle() * Mathf.Rad2Deg;
                log.Info($"{tag}{label}: after activation HPL2 angle {before:0.0}°, HingeJoint.angle {hinge.angle:0.0}° " +
                         $"({(Mathf.Abs(before - hinge.angle) < 0.5f ? "same zero" : "ZERO SHIFTED")})");
                Run(world, 180, () => pb.AddTorque(-pin * 20f));
                log.Info($"{tag}{label}: torque -pin 3 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ~0, min limit)");
                Run(world, 120, () => pb.AddTorque(pin * 20f));
                log.Info($"{tag}{label}: torque +pin 2 s: angle {joint.GetAngle() * Mathf.Rad2Deg:0.0}° (expected ~90, max limit)");
            }

            // Opened while off (SetupDoorPhysics on an inactive entity), then switched on.
            Open(0.8f);
            HplPhysicsWorld.SetGameObjectActive(entity, bodies, true);
            Check("Hinge opened while inactive (72°)");

            // Switched off and on while open.
            HplPhysicsWorld.SetGameObjectActive(entity, bodies, false);
            HplPhysicsWorld.SetGameObjectActive(entity, bodies, true);
            Check("Hinge switched off / on at 90°");
            Object.DestroyImmediate(entity);
        }

        static void Slider(ImportLog log)
        {
            var (entity, body) = Entity("Drawer", new Vector3(5f, 1f, 0f), new Vector3(0.5f, 0.2f, 0.5f));
            var jointGo = new GameObject("Joint");
            jointGo.transform.SetParent(entity.transform, false);
            var data = jointGo.AddComponent<AmnesiaJoint>();
            data.type = HplJointType.Slider;
            data.jointName = "Drawer_Slider";
            data.childBody = body;
            data.pinDir = Vector3.forward;
            data.minDistance = 0f;
            data.maxDistance = 0.5f;

            var world = new HplPhysicsWorld();
            world.AddEntity(entity.transform, null, false);
            var joint = world.Joints[0];
            var pb = joint.Child;
            Vector3 pin = joint.PinDir;
            Run(world, 120, () => pb.AddForce(pin * 10f));
            log.Info($"Slider force +pin 2 s: distance {joint.GetDistance():0.000} (expected ~0.5)");
            Run(world, 180, () => pb.AddForce(-pin * 10f));
            log.Info($"Slider force -pin 3 s: distance {joint.GetDistance():0.000} (expected ~0)");
            Object.DestroyImmediate(entity);
        }
    }
}
