using System;
using System.Collections.Generic;
using RTXMnesia.Hpl;
using RTXMnesia.World;
using UnityEngine;

namespace RTXMnesia.Dynamics
{
    /// <summary>
    /// The map's rigid body world (port of iPhysicsWorld::Update, PhysicsWorld.cpp): creates Rigidbodies and joints
    /// from the imported <see cref="AmnesiaBody"/> / <see cref="AmnesiaJoint"/> data and runs one step around the
    /// PhysX simulation: bodies before (force callback, static movement), simulate, joints after (pivots, breaking),
    /// bodies after. The character body is moved by the player before this (HplCharacterBody).
    ///
    /// In play mode Unity simulates after FixedUpdate (Rigidbody interpolation needs that); the map calls
    /// <see cref="BeforeSimulate"/> in FixedUpdate and <see cref="AfterSimulate"/> after the physics step. In edit
    /// mode (simulation tools) <see cref="Step"/> runs all three with Physics.Simulate.
    /// </summary>
    public sealed class HplPhysicsWorld
    {
        /// <summary>Layer for bodies with CollideNonCharacter = false: no contacts with anything, queries still see it.</summary>
        public const int NoCollideLayer = 30;

        public readonly List<HplPhysicsBody> Bodies = new();
        public readonly List<HplJoint> Joints = new();
        /// <summary>The verlet ropes (iPhysicsWorld::mlstRopes).</summary>
        public readonly List<HplPhysicsRope> Ropes = new();
        readonly Dictionary<Rigidbody, HplPhysicsBody> _byRigidbody = new();
        readonly Dictionary<AmnesiaBody, HplPhysicsBody> _byData = new();
        readonly List<Collider> _characterShapes = new();
        readonly Collider[] _overlaps = new Collider[64];
        static bool _layersSet;

        /// <summary>Impact, scrape and roll sounds (set its Sound and Surfaces).</summary>
        public readonly HplSurfaceSounds SurfaceSounds;

        public HplPhysicsWorld()
        {
            SurfaceSounds = new HplSurfaceSounds(this);
            if (_layersSet) return;
            _layersSet = true;
            for (int layer = 0; layer < 32; layer++) Physics.IgnoreLayerCollision(NoCollideLayer, layer, true);
        }

        /// <summary>iPhysicsWorld::FadeoutAllLoopSounds: frozen props must not keep scraping / creaking in UI.</summary>
        public void FadeOutLoopSounds(float speed)
        {
            SurfaceSounds.FadeOutLoopSounds(speed);
            foreach (var joint in Joints) joint.FadeOutLoopSound(speed);
        }

        /// <summary>Creates the bodies of an entity (body name "&lt;entity&gt;_&lt;body&gt;") and then its joints.</summary>
        public List<HplPhysicsBody> AddEntity(Transform entity, HplSurfaces surfaces, bool interpolate)
        {
            var created = new List<HplPhysicsBody>();
            entity.TryGetComponent<AmnesiaEntity>(out var source);
            var joints = entity.GetComponentsInChildren<AmnesiaJoint>(true);
            bool shackles = IsSingleShackle(source?.file);
            foreach (var data in entity.GetComponentsInChildren<AmnesiaBody>(true))
            {
                if (_byData.ContainsKey(data)) continue;
                if (source != null && source.file == "entities/lab/funnel/funnel.ent")
                    AlignFunnelColliders(data);
                var fitted = source != null ? HplSolidPropCollision.Fit(data, source.file, joints) : null;
                var body = new HplPhysicsBody(this, entity.name + "_" + data.name, data, surfaces, interpolate, fitted);
                // Floor contact can drive a link into its neighbour or against a joint limit.
                // Cap PhysX's separation speed so that correcting the overlap does not whip the chain.
                if (shackles && !body.IsStatic) body.Rigidbody.maxDepenetrationVelocity = 1f;
                Bodies.Add(body);
                _byRigidbody[body.Rigidbody] = body;
                _byData[data] = body;
                created.Add(body);
                UpdateCharacterCollision(body);
            }
            foreach (var data in joints)
            {
                if (data.childBody == null || !_byData.TryGetValue(data.childBody, out var child)) continue;
                HplPhysicsBody parent = null;
                if (data.parentBody != null) _byData.TryGetValue(data.parentBody, out parent);
                Joints.Add(new HplJoint(this, data, parent, child));
            }
            return created;
        }

        internal static bool IsSingleShackle(string file) => file is
            "entities/prison/shackles/shackles_single.ent" or "entities/prison/shackles/shackles_single_long.ent";

        // funnel.ent repeats the entity-space cylinder poses in the body-relative fields.
        // The body itself already turns local Y into Z. Keep the three original cylinders
        // along the mesh's local Y, with the rim at the positive end and the stem at the negative.
        static void AlignFunnelColliders(AmnesiaBody body)
        {
            var mesh = body.GetComponentInChildren<MeshFilter>(true).transform;
            foreach (var cylinder in body.GetComponentsInChildren<MeshCollider>(true))
            {
                var t = cylinder.transform;
                if (t.localRotation == mesh.localRotation) continue; // Already aligned, e.g. a clone.
                var offset = mesh.localRotation * Vector3.up * t.localPosition.z;
                t.SetLocalPositionAndRotation(mesh.localPosition + offset, mesh.localRotation);
            }
        }

        /// <summary>Dev check only (PhysicsTests): false switches the joint-zero pose of <see cref="SetGameObjectActive"/> off.</summary>
        public static bool JointZeroOnActivate = true;

        /// <summary>
        /// GameObject.SetActive for an entity with jointed bodies. PhysX creates a joint when its GameObject turns
        /// active and takes the bodies' relative pose at that moment as angle 0 (HingeJoint.angle, the limits), while
        /// HPL2 / <see cref="HplJoint.GetAngle"/> measure from the pose at setup. A door opened while its entity was
        /// off (cLuxProp_SwingDoor::SetupDoorPhysics with OpenAmount, 03_archives mansion_8) or switched off and on
        /// while open had its limits shifted by the open angle and could not be closed. So the bodies of the joints
        /// that are created now are put in their setup pose for the activation and back in their pose right after.
        /// </summary>
        public static void SetGameObjectActive(GameObject gameObject, IEnumerable<HplPhysicsBody> bodies, bool active)
        {
            if (!active || gameObject.activeSelf || !JointZeroOnActivate)
            {
                gameObject.SetActive(active);
                return;
            }
            var poses = new Dictionary<HplPhysicsBody, (Vector3 position, Quaternion rotation)>();
            var setup = new Dictionary<HplPhysicsBody, (Vector3 position, Quaternion rotation)>();
            void Add(HplJoint joint, HplPhysicsBody body)
            {
                // A body already in the physics scene stays (a parent outside the entity): the other one is put in
                // the setup pose relative to it.
                if (body == null || poses.ContainsKey(body) || body.Data.gameObject.activeInHierarchy) return;
                poses[body] = (body.Position, body.Rotation);
                var pose = joint.CreatePose(body);
                var other = body == joint.Child ? joint.Parent : null;
                if (other != null && other.Data.gameObject.activeInHierarchy)
                {
                    var otherSetup = joint.CreatePose(other);
                    Matrix4x4 m = Matrix4x4.TRS(other.Position, other.Rotation, Vector3.one)
                                  * Matrix4x4.TRS(otherSetup.position, otherSetup.rotation, Vector3.one).inverse
                                  * Matrix4x4.TRS(pose.position, pose.rotation, Vector3.one);
                    pose = (m.GetPosition(), m.rotation);
                }
                setup[body] = pose;
            }
            if (bodies != null)
                foreach (var body in bodies)
                    foreach (var joint in body.Joints)
                    {
                        if (!joint.PendingCreation || !joint.Joint.transform.IsChildOf(gameObject.transform)) continue;
                        Add(joint, joint.Child);
                        Add(joint, joint.Parent);
                    }
            foreach (var (body, pose) in setup) body.Data.transform.SetPositionAndRotation(pose.position, pose.rotation);
            gameObject.SetActive(true);
            foreach (var (body, pose) in poses) body.SetPose(pose.position, pose.rotation);
        }

        public HplPhysicsBody BodyOf(Rigidbody rb) => rb != null && _byRigidbody.TryGetValue(rb, out var b) ? b : null;

        public HplPhysicsBody BodyOf(Collider c) => c != null ? BodyOf(c.attachedRigidbody) : null;

        public HplPhysicsBody BodyOf(AmnesiaBody data) => data != null && _byData.TryGetValue(data, out var b) ? b : null;

        /// <summary>The character's shapes: bodies with CollideCharacter = false get no contacts with them.</summary>
        public void SetCharacterShapes(IEnumerable<Collider> shapes)
        {
            _characterShapes.Clear();
            _characterShapes.AddRange(shapes);
            foreach (var body in Bodies) UpdateCharacterCollision(body);
        }

        internal void UpdateCharacterCollision(HplPhysicsBody body)
        {
            // The character controller still resolves overlap itself. Suppress solver impulses
            // from its moving shape on bodies that should not be pushed by walking into them.
            bool ignore = !body.CollideCharacter || !body.Data.canBePushedByCharacter;
            foreach (var shape in _characterShapes)
                foreach (var c in body.Colliders)
                    if (shape != null && c != null) Physics.IgnoreCollision(shape, c, ignore);
        }

        /// <summary>Deepest authored overlap of a jointed body that is left without contacts (Newton allowed this much).</summary>
        public const float MaxRestOverlap = 0.005f;
        readonly List<(Collider own, Collider other)> _restOverlaps = new();
        /// <summary>The collider pairs <see cref="IgnoreRestOverlaps"/> left without contacts (jointed body's, other).</summary>
        public IReadOnlyList<(Collider own, Collider other)> RestOverlaps => _restOverlaps;

        /// <summary>
        /// Authored rest overlaps (deviation, 2026-11-27): Newton let a body rest a few millimetres inside another
        /// without pushing it out. PhysX pushes it out; for a hinge or slider child the joint holds it in place, the
        /// normal force grows and friction locks the joint: the panel of work_desk_door.ent sits 1 mm into the bottom
        /// shelf of its desk (another entity) and the door did not open. So, in the loaded pose (before a save is
        /// applied), the colliders of a dynamic hinge / slider child get no contacts with the non-dynamic colliders
        /// they already overlap by at most <see cref="MaxRestOverlap"/>. The joint limits still hold the body.
        /// </summary>
        public void IgnoreRestOverlaps()
        {
            Physics.SyncTransforms();
            var pairs = new HashSet<(Collider, Collider)>(_restOverlaps);
            foreach (var joint in Joints)
            {
                if (joint.Type != HplJointType.Hinge && joint.Type != HplJointType.Slider) continue;
                var child = joint.Child;
                if (child.IsStatic) continue;
                foreach (var own in child.Colliders)
                {
                    if (own == null || !own.enabled || own.isTrigger || own.gameObject.layer == NoCollideLayer) continue;
                    var bounds = own.bounds;
                    int count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents + Vector3.one * MaxRestOverlap, _overlaps,
                                                           Quaternion.identity, Physics.AllLayers, QueryTriggerInteraction.Ignore);
                    for (int i = 0; i < count; i++)
                    {
                        var other = _overlaps[i];
                        var rb = other.attachedRigidbody;
                        if (rb == child.Rigidbody || (rb != null && !rb.isKinematic) || other.gameObject.layer == NoCollideLayer) continue;
                        if (other.gameObject.layer == HplPhysics.CharacterLayer || _characterShapes.Contains(other) || pairs.Contains((own, other))) continue;
                        if (!Physics.ComputePenetration(own, own.transform.position, own.transform.rotation,
                                                        other, other.transform.position, other.transform.rotation, out _, out float depth)
                            || depth > MaxRestOverlap) continue;
                        Physics.IgnoreCollision(own, other, true);
                        pairs.Add((own, other));
                        _restOverlaps.Add((own, other));
                    }
                }
            }
        }

        /// <summary>A collider turned off and on again forgets IgnoreCollision: set the rest overlaps of the body again.</summary>
        internal void ReapplyRestOverlaps(HplPhysicsBody body)
        {
            foreach (var (own, other) in _restOverlaps)
                if (own != null && other != null && (Array.IndexOf(body.Colliders, own) >= 0 || Array.IndexOf(body.Colliders, other) >= 0))
                    Physics.IgnoreCollision(own, other, true);
        }

        /// <summary>iPhysicsWorld::EnableBodiesInBV for a static body moving through others (UpdateBeforeSimulate).</summary>
        internal void WakeBodiesNear(HplPhysicsBody body)
        {
            if (!body.TryGetBounds(out Bounds bounds)) return;
            int count = Physics.OverlapBoxNonAlloc(bounds.center, bounds.extents * 1.2f, _overlaps, Quaternion.identity,
                                                   Physics.AllLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                var rb = _overlaps[i].attachedRigidbody;
                if (rb != null && rb != body.Rigidbody && !rb.isKinematic) rb.WakeUp();
            }
        }

        /// <summary>iPhysicsWorld::CreateRope.</summary>
        public HplPhysicsRope CreateRope(string name, Vector3 hplStart, Vector3 hplEnd)
        {
            var rope = new HplPhysicsRope(name, this, hplStart, hplEnd) { Sound = SurfaceSounds.Sound };
            Ropes.Add(rope);
            return rope;
        }

        /// <summary>iPhysicsWorld::GetRope: by name, exact.</summary>
        public HplPhysicsRope GetRope(string name) => Ropes.Find(r => r.Name == name);

        public HplPhysicsRope GetRopeFromUniqueId(int id) => Ropes.Find(r => r.UniqueId == id);

        // iPhysicsWorld::Update: the ropes before the character and rigid bodies (they only add forces), and after
        // the bodies' after-simulation update.
        public void BeforeSimulate(float timeStep)
        {
            foreach (var rope in Ropes) rope.UpdateBeforeSimulate(timeStep);
            foreach (var body in Bodies) body.BeforeSimulate(timeStep);
            foreach (var joint in Joints) joint.BeforeSimulate();
            SurfaceSounds.BeforeSimulate();
        }

        public void AfterSimulate(float timeStep)
        {
            for (int i = 0; i < Joints.Count;)
            {
                var joint = Joints[i];
                if (joint.CheckBreakage())
                {
                    joint.Destroy();
                    Joints.RemoveAt(i);
                }
                else i++;
            }
            foreach (var body in Bodies) body.AfterSimulate(timeStep);
            foreach (var joint in Joints) joint.DampHingeLimitJitter();
            foreach (var joint in Joints) joint.UpdateSound();
            SurfaceSounds.AfterSimulate(timeStep);
            foreach (var rope in Ropes) rope.UpdateAfterSimulate();
        }

        /// <summary>A whole step with an explicit simulation (edit mode, Physics.simulationMode = Script).</summary>
        public void Step(float timeStep)
        {
            BeforeSimulate(timeStep);
            Physics.Simulate(timeStep);
            AfterSimulate(timeStep);
        }

        /// <summary>Removes destroyed bodies and every joint they are part of.</summary>
        public void RemoveBodies(IEnumerable<HplPhysicsBody> bodies)
        {
            foreach (var body in new List<HplPhysicsBody>(bodies))
            {
                foreach (var joint in new List<HplJoint>(body.Joints)) DestroyJoint(joint);
                // ~iPhysicsBody: attached verlet containers let go of it.
                foreach (var rope in Ropes) rope.RemoveAttachedBody(body);
                SurfaceSounds.OnBodyRemoved(body);
                Bodies.Remove(body);
                _byRigidbody.Remove(body.Rigidbody);
                _byData.Remove(body.Data);
            }
        }

        public void DestroyJoint(HplJoint joint)
        {
            joint.Destroy();
            Joints.Remove(joint);
        }
    }
}
