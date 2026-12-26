using System;
using UnityEngine;

namespace RTXMnesia.World
{
    /// <summary>Poses the skin of an unanimated physics prop from its .ent body attachments.</summary>
    public sealed class HplRagdollPose : MonoBehaviour
    {
        [Serializable]
        public struct Binding
        {
            public Transform bone;
            public Transform body;
            public Vector3 localPosition;
            public Quaternion localRotation;

            public Binding(Transform bone, Transform body)
            {
                this.bone = bone;
                this.body = body;
                localPosition = body.InverseTransformPoint(bone.position);
                localRotation = Quaternion.Inverse(body.rotation) * bone.rotation;
            }
        }

        public Binding[] bindings = Array.Empty<Binding>();

        void LateUpdate() => SyncPose();

        public void SyncPose()
        {
            foreach (var binding in bindings)
                binding.bone.SetPositionAndRotation(binding.body.TransformPoint(binding.localPosition),
                    binding.body.rotation * binding.localRotation);
        }
    }
}
