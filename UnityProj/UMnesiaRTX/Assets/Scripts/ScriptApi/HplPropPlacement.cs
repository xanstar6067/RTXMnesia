using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.Save;
using RTXMnesia.World;
using UnityEngine;

namespace RTXMnesia.ScriptApi
{
    // Measured exceptions to authored placement. Apply to scene instances before creating the bodies,
    // never to templates, script spawns or the shared .ent assets. Move chain assemblies as a unit.
    static class HplPropPlacement
    {
        static Vector3 LooseStoneOffset => new(-0.437f, 0.311f, 0);

        public static bool OutsideLevel(string map, string name) => map == "10_daniels_room" && name == "wine01_2";

        public static void Apply(string map, Transform entity)
        {
            string name = entity.name;
            // Stray empty bottle 73 m beyond the last object of the level, above empty space.
            if (OutsideLevel(map, name))
            {
                entity.gameObject.SetActive(false);
                return;
            }
            // The tilted drawer can fall through the thin rim of its neighbour. Start it flat beside it.
            if (map == "10_daniels_room" && name == "chest_of_drawers_nice_broken_1")
                foreach (var part in entity.GetComponentsInChildren<AmnesiaBody>(true))
                    if (part.hplId == 32) part.transform.SetPositionAndRotation(DrawerPosition, DrawerRotation);
            if (map == "10_daniels_room" && name == "chest_of_drawers_simple_broken_1")
                foreach (var part in entity.GetComponentsInChildren<AmnesiaBody>(true))
                    if (part.hplId == 30) part.transform.position += HplSpace.Direction(new Vector3(0, 0.05f, 0.17f));
            // Pre-broken box on the desk. Separate the six fragments without scaling them.
            if (map == "10_daniels_room" && name == "wood_box_small01_broken_1")
                foreach (var part in entity.GetComponentsInChildren<AmnesiaBody>(true))
                    part.transform.position += HplSpace.Direction(new Vector3(
                        part.hplId is 25 or 28 or 30 ? 0.06f : -0.06f,
                        part.hplId switch { 29 or 30 => 0.02f, 27 => 0.16f, _ => 0.12f },
                        part.hplId is 25 or 26 ? -0.13f : 0));
            // The axle is concentric with roof_wheel_1. It belongs to the static ceiling mount,
            // but has mass and no joint. The two scripted wheels remain separate and rotate as before.
            if (map == "01_cells" && name == "roof_mount_1")
                foreach (var part in entity.GetComponentsInChildren<AmnesiaBody>(true))
                    if (part.name == "Body_3") part.mass = 0f;
            if (map == "01_old_archives" && name == "plate_broken_1" && entity.Find("Body_5") is Transform shard)
                shard.position += Vector3.up * 0.045f;
            if (map == "18_cistern" && name == "valve_iron_rusty02_1")
                foreach (var part in entity.GetComponentsInChildren<AmnesiaBody>(true))
                    if (part.hplId == 14) part.canBePushedByCharacter = false;
            if (map == "18_cistern" && name == "bridge_chained_1")
                foreach (var joint in entity.GetComponentsInChildren<AmnesiaJoint>(true))
                {
                    if (joint.type != HplJointType.Hinge) continue;
                    // The span lands at +52°. A blow from below must not push it past vertical
                    // in the opposite direction, where gravity holds it against the back wall.
                    joint.minAngle = -10f * Mathf.Deg2Rad;
                    joint.maxAngle = 90f * Mathf.Deg2Rad;
                }
            if (map == "09_back_hall" && name == "elevator_door_1")
                foreach (var leaf in entity.GetComponentsInChildren<BoxCollider>(true))
                {
                    if (leaf.name is not ("Shape_3_box" or "Shape_4_box")) continue;
                    // The gate overlaps the hall-side frame at the closed hinge stop.
                    // Inset that face of each box; keep the cabin-side face and the visible gate in place.
                    float inset = leaf.transform.InverseTransformVector(Vector3.left * 0.055f).z;
                    leaf.center += Vector3.forward * (inset * 0.5f);
                    leaf.size -= Vector3.forward * Mathf.Abs(inset);
                }
            // These leaning books are too tall to fit between the two shelves and their neighbours.
            // Keep the mesh and the collision box together, with the original slope.
            float scale = (map, name) switch
            {
                ("11_study", "tome01_1" or "tome01_4" or "tome01_8" or "tome01_10" or "tome01_14" or
                    "tome01_16" or "tome01_18" or "tome01_20" or "tome01_24") => 0.88f,
                ("21_torture_nave", "tome01_2") => 0.86f,
                ("23_torture_transept", "tome01_4" or "tome01_8") => 0.88f,
                ("02_library", "tome01_4" or "tome01_8" or "tome01_18" or "tome01_20" or "tome01_21" or
                    "tome01_27" or "tome01_30" or "tome01_38" or "tome01_40") => 0.9f,
                ("02_library", "tome01_11" or "tome01_14" or "tome01_57" or "tome01_60" or "tome01_62" or "tome01_65") => 0.8f,
                // Both ends of the beam touch geometry, leaving no room to move it sideways.
                ("26_torture_nave_redux", "wood_wood_beam_1") => 0.96f,
                _ => 1f
            };
            if (scale != 1f) entity.localScale *= scale;

            // Lay the broken cog flat in front of the pipe and align the letter with the shelf.
            if (map == "22_torture_chancel" && name == "cogwheel_small_broken01_2")
                entity.rotation = HplSpace.Rotation(new Vector3(Mathf.PI * 0.5f, 0, 0));
            if (map == "02_library" && name == "note_letter_1")
                entity.rotation = HplSpace.Rotation(new Vector3(0, -1.11814f, 0));

            // Offsets in HPL metres. Resolve compound shapes as a whole (the funnel's stem and rim
            // start on opposite sides of a shelf, so the two contact normals disagree).
            Vector3 offset = (map, name) switch
            {
                ("01_old_archives", "funnel_1") => new(0, 0.015f, 0),
                ("01_old_archives", "arabic_statue_1") => new(-0.187f, 0.032f, -0.05f),
                ("05_wine_cellar", "wine01_23" or "wine01_25") => new(0, 0.012f, -0.07f),
                ("05_wine_cellar", "big_rock_3") => new(-0.5f, 0.45f, 0.9f),
                ("18_cistern", "stone_med01_brown_3") => new(0.65f, 1.35f, -0.25f),
                ("22_torture_chancel", "cogwheel_small_broken01_4") => new(0, 0.24f, 0),
                // Centre the loop around the beam, with the three loose links clear of its side.
                ("05_wine_cellar", "chain_beam_3" or "chain_beam_4" or "chain_beam_5") => new(0, 0, 0.18f),
                ("05_wine_cellar", "chain_beam_6" or "chain_beam_7") => new(0, 0, -0.18f),
                ("04_wine_cellar_lab", "chair_wood_5") => new(0.02f, 0.04f, -0.07f),
                ("08_cellar_maze", "bag01_5") => new(-0.56f, 0.32f, 0),
                ("08_cellar_maze", "chair_wood_2") => new(0.1f, 0.04f, 0),
                ("13_machine_room", "chair_wood_1") => new(-0.12f, 0.035f, 0),
                ("06_distillery", "wood_box02_2") => new(1.05f, 0.01f, 0),
                ("10_daniels_room", "book01_6") => new(0.004f, 0.015f, -0.014f),
                ("10_daniels_room", "arabic_statue_1") => new(0, 0.03f, 0),
                ("11_study", "funnel_1") => new(0, 0.1f, 0),
                ("11_study", "shovel_1") => new(-0.25f, 0.04f, 0),
                ("11_study", "tome01_29") => new(0, 0.052f, 0),
                ("11_study", "vase01_2") => new(0.286f, 0.006f, 0.077f),
                ("11_study", "book01_24") => new(-0.149f, 0.025f, 0),
                ("12_storage", "wine01_11" or "wine01_12") => new(0, 0.052f, 0),
                ("12_storage", "cogwheel_large_broken_2") => new(0.478f, 0.096f, 0.318f),
                ("12_storage", "cogwheel_small_broken01_2") => new(-0.45f, 0.28f, 0),
                ("12_storage", "cogwheel_small_broken01_3") => new(-0.271f, 0.007f, 0.157f),
                ("12_storage", "rolled_up_carpet_2") => new(0, 0.055f, 0.172f),
                ("12_storage", "wooden_board01_8" or "wooden_board01_10") => new(0, 0.025f, -0.07f),
                ("12_storage", "barrel01_70") => new(0, 0.02f, 0.08f),
                ("12_storage", "cogwheel_large_broken_4") => new(0.28f, 0.02f, -0.15f),
                ("12_storage", "cogwheel_small_broken01_4") => new(0.13f, 0.065f, -0.09f),
                ("15_prison_north", "bed_simple_3") => new(0.107f, 0.079f, -0.029f),
                ("15_prison_north", "rock_debris_brown01_5") => new(0.04f, 0.01f, 0),
                ("17_control_room", "wood_box02_5") => new(0.011f, 0.007f, 0.039f),
                ("17_control_room", "rock_debris03_1") => new(-0.22f, 0.08f, 0),
                ("19_morgue", "human_bone_4") => new(0.106f, 0.088f, 0.062f),
                ("19_morgue", "human_bone_17") => new(-0.021f, -0.006f, 0.012f),
                ("22_torture_chancel", "book02_3") => new(0, 0.045f, 0),
                ("22_torture_chancel", "cogwheel_small_broken01_2") => new(0.8f, -0.76f, -0.92f),
                ("25_cell_tunnels", "bed_simple_3" or "bed_simple_4") => new(0.018f, -0.008f, -0.068f),
                ("26_torture_nave_redux", "funnel_1") => new(0, 0.105f, 0),
                ("26_torture_nave_redux" or "29_orb_chamber", "rock_debris02_1") => new(0.032f, 0.088f, 0.119f),
                ("26_torture_nave_redux" or "29_orb_chamber", "stone_small01_brown_5") => new(0, 0.05f, 0.3f),
                ("26_torture_nave_redux", "rock_debris02_3") => new(-0.218f, 0.124f, 0.126f),
                // In 26 the cave-in has collision. Put the loose debris on the room side of it.
                ("26_torture_nave_redux", "wooden_board03_2" or "wooden_board03_3" or "wooden_board03_7" or
                    "wooden_board03_8") => new(-1.65f, 0.3f, 0),
                ("26_torture_nave_redux", "wooden_board03_9") => new(-1.72f, 0.37f, 0),
                ("26_torture_nave_redux", "wooden_board03_10") => new(-1.65f, 0.39f, 0),
                ("26_torture_nave_redux", "rock_debris01_7" or "rock_debris01_9" or "rock_debris01_10") => new(-1.85f, 0.55f, 0),
                ("26_torture_nave_redux", "rock_debris01_8") => new(-1.85f, 0.66f, 0),
                ("26_torture_nave_redux", "stone_small01_brown_22") => new(0, 0.44f, 0),
                ("26_torture_nave_redux", "stone_small01_brown_25") => new(-0.07f, 0.145f, 0.121f),
                ("26_torture_nave_redux", "stone_small01_brown_27") => new(0.028f, 0.053f, 0.105f),
                ("27_torture_chancel_redux", "sheet_metal03_2") => new(-0.05f, 0.025f, 0),
                ("01_cells", "cell_bucket_6") => new(0, 0.185f, 0),
                ("01_cells", "violin_1") => new(0, 0.007f, -0.04f),
                ("02_library", "book01_62") => new(-0.06f, 0.038f, 0.104f),
                ("02_library", "book02_44") => new(0, 0.232f, 0),
                ("02_library", "note_letter_1") => new(-0.014f, 0.005f, -0.023f),
                ("02_library", "rolled_up_carpet_1") => new(0, 0.063f, 0),
                ("02_library", "rolled_up_carpet_4") => new(0, 0.06f, 0),
                ("02_library", "tome01_27") => new(0.05f, 0, 0.09f),
                ("03_dungeon", "wood_box02_2") => new(0, 0.01f, 0.38f),
                ("03_dungeon", "note_envelope_1") => new(0, 0.006f, 0),
                ("04_final", "rock_debris03_294") => new(-0.124f, 0.02f, 0),
                ("04_final", "rock_debris03_295") => LooseStoneOffset,
                ("04_final", "stone_small01_124") => new(0, 0.045f, 0),
                _ => default
            };
            if (offset != Vector3.zero) entity.position += HplSpace.Direction(offset);
        }

        static Vector3 DrawerPosition => HplSpace.Position(new Vector3(11.39f, 0.32f, 13.37f));
        static Quaternion DrawerRotation => HplSpace.Rotation(new Vector3(0, -0.035f, 0));

        public static void RestoreCisternBridge(string level, HplProp prop)
        {
            if (level != "18_cistern" || prop.Name != "bridge_chained_1") return;
            foreach (var joint in prop.Joints)
            {
                if (joint.Type != HplJointType.Hinge) continue;
                joint.SetMinAngle(joint.Data.minAngle);
                joint.SetMaxAngle(joint.Data.maxAngle);
                // Older saves can have the released span lying past vertical. Restart its
                // fall from the raised pose without restoring the chain or the quest.
                if (joint.GetAngle() > -40f * Mathf.Deg2Rad || joint.Broken) continue;
                var span = joint.Child;
                var (position, rotation) = joint.CreatePose(span);
                span.SetPose(position, rotation);
                span.LinearVelocity = span.AngularVelocity = Vector3.zero;
                span.WakeUp();
            }
        }

        public static void RecoverDrawers(string level, HplProp prop)
        {
            if (level != "10_daniels_room" || prop.Name != "chest_of_drawers_nice_broken_1") return;
            var loose = prop.GetBodyFromId(32);
            var other = prop.GetBodyFromId(34);
            if (loose == null || other == null || (loose.Position - DrawerPosition).sqrMagnitude > 1f ||
                (other.HplPosition - new Vector3(11.66f, 0.1f, 12.02f)).sqrMagnitude > 0.09f) return;
            foreach (var a in loose.Colliders)
                foreach (var b in other.Colliders)
                    if (Physics.ComputePenetration(a, a.transform.position, a.transform.rotation,
                        b, b.transform.position, b.transform.rotation, out _, out float depth) && depth > 0.01f)
                    {
                        loose.SetPose(DrawerPosition, DrawerRotation);
                        loose.LinearVelocity = loose.AngularVelocity = Vector3.zero;
                        // The restored bottom extends into papers lying beneath the second drawer.
                        other.SetPose(other.Position + Vector3.up * 0.04f, other.Rotation);
                        other.LinearVelocity = other.AngularVelocity = Vector3.zero;
                        return;
                    }
        }

        // Keep coherent poses and ordinary swings. A legacy solver explosion can leave several
        // links moving rapidly while already spinning above the body's configured angular limit.
        public static bool DiscardUnstableShacklePose(HplProp prop, SavedFullEntity saved)
        {
            if (!HplPhysicsWorld.IsSingleShackle(prop.Component.file) || saved.joints.Exists(j => j.broken))
                return false;
            int unstableLinks = 0;
            for (int i = 0; i < prop.PhysicsBodies.Count && i < saved.bodies.Count; i++)
            {
                var body = prop.PhysicsBodies[i];
                var state = saved.bodies[i];
                float angularLimit = body.Rigidbody.maxAngularVelocity;
                if (body.IsStatic || state.linearVelocity.sqrMagnitude <= 4f * 4f ||
                    state.angularVelocity.sqrMagnitude <= angularLimit * angularLimit)
                    continue;
                unstableLinks++;
                if (unstableLinks >= 2) return true;
            }
            return false;
        }

        // Old saves may be many kilometres below a one-sided floor, or still vibrating in the shelf.
        // Return true when the saved pose and velocity should be skipped.
        public static bool RecoverPose(HplMap map, string level, string name, HplPhysicsBody body, SavedBody saved)
        {
            if (level == "01_cells" && name == "roof_mount_1") return body.Data.name == "Body_3";
            if ((level, name) is ("11_study", "tome01_29") or ("12_storage", "wine01_11" or "wine01_12")
                or ("22_torture_chancel", "book02_3") or ("04_final", "rock_debris03_295"))
            {
                // Compare against the original vertical trajectory, including the missing floor at the wall.
                Vector3 delta = saved.position - body.Position;
                if (name == "rock_debris03_295") delta += HplSpace.Direction(LooseStoneOffset);
                return delta.y < -0.04f && Mathf.Abs(delta.x) < 0.01f && Mathf.Abs(delta.z) < 0.01f;
            }

            if (name != "funnel_1") return false;
            string shelf = level switch
            {
                "11_study" => "shelf_no_back_2",
                "01_old_archives" => "shelf02_11",
                "26_torture_nave_redux" => "shelf02_2",
                _ => null
            };
            if (shelf == null) return false;
            var support = map.transform.Find("Entities/" + shelf);
            if (support == null) return false;
            var rotation = saved.rotation * Quaternion.Inverse(body.Rotation);
            float Depth(BoxCollider board, Vector3 position)
            {
                float deepest = 0f;
                foreach (var own in body.Colliders)
                    if (Physics.ComputePenetration(own, position + rotation * (own.transform.position - body.Position),
                            rotation * own.transform.rotation, board, board.transform.position, board.transform.rotation,
                            out _, out float depth)) deepest = Mathf.Max(deepest, depth);
                return deepest;
            }
            foreach (var board in support.GetComponentsInChildren<BoxCollider>())
            {
                if (Depth(board, saved.position) <= 0.01f) continue;
                if ((saved.position - body.Position).sqrMagnitude <= 0.25f * 0.25f) return true;
                // Preserve where the player put the funnel. With the corrected rim straddling
                // a board, PhysX can otherwise eject it down through the shelf on the first step.
                var bounds = board.bounds;
                if (saved.position.y < bounds.max.y || bounds.size.y >= bounds.size.x ||
                    bounds.size.y >= bounds.size.z) continue;
                var lifted = saved.position;
                for (int i = 0; i < 100; i++)
                {
                    lifted.y += 0.002f;
                    if (Depth(board, lifted) > 0f) continue;
                    body.SetPose(lifted, saved.rotation);
                    return true;
                }
            }
            return false;
        }
    }
}
