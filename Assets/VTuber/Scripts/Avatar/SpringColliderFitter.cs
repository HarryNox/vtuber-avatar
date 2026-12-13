using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace VTuber.Avatar
{
    // Many models ship arm colliders that are much thinner than their sleeves, so hair sinks into the clothes
    // once the arms are lowered. This measures the skinned mesh around each arm bone and adds capsule colliders
    // that match the visible surface.
    public static class SpringColliderFitter
    {
        public struct Capsule
        {
            public Transform Bone;
            public Vector3 Tail;
            public float Radius;
        }

        static readonly (HumanBodyBones bone, HumanBodyBones child)[] Segments =
        {
            (HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm),
            (HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };

        public static List<Capsule> Measure(Vrm10Instance instance)
        {
            var result = new List<Capsule>();
            var renderers = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var distances = new List<float>();
            foreach (var (boneId, childId) in Segments)
            {
                if (!instance.TryGetBoneTransform(boneId, out var bone) || bone == null) continue;
                if (!instance.TryGetBoneTransform(childId, out var child) || child == null) continue;
                Vector3 tail = bone.InverseTransformPoint(child.position);
                float lengthSq = tail.sqrMagnitude;
                if (lengthSq < 1e-6f) continue;

                distances.Clear();
                foreach (var smr in renderers)
                {
                    var mesh = smr.sharedMesh;
                    if (mesh == null) continue;
                    int index = System.Array.IndexOf(smr.bones, bone);
                    if (index < 0) continue;
                    var bindposes = mesh.bindposes;
                    if (index >= bindposes.Length) continue;
                    var weights = mesh.boneWeights;
                    if (weights.Length == 0) continue;
                    var vertices = mesh.vertices;
                    var bind = bindposes[index];
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        var w = weights[i];
                        if (!(w.boneIndex0 == index && w.weight0 >= 0.5f)) continue;
                        Vector3 p = bind.MultiplyPoint3x4(vertices[i]);
                        float t = Mathf.Clamp01(Vector3.Dot(p, tail) / lengthSq);
                        distances.Add((p - tail * t).magnitude);
                    }
                }
                if (distances.Count < 24) continue;
                distances.Sort();
                float radius = distances[(int)(distances.Count * 0.7f)];
                result.Add(new Capsule { Bone = bone, Tail = tail, Radius = Mathf.Clamp(radius, 0.01f, 0.2f) });
            }
            return result;
        }

        public static int Apply(Vrm10Instance instance, List<Capsule> capsules)
        {
            var springBone = instance.SpringBone;
            int added = 0;
            foreach (var capsule in capsules)
            {
                VRM10SpringBoneColliderGroup group = null;
                float existing = 0f;
                foreach (var g in springBone.ColliderGroups)
                {
                    foreach (var c in g.Colliders)
                    {
                        if (c == null || c.transform != capsule.Bone) continue;
                        group ??= g;
                        existing = Mathf.Max(existing, c.Radius);
                    }
                }
                if (capsule.Radius <= existing + 0.005f) continue;

                if (group == null)
                {
                    group = capsule.Bone.gameObject.AddComponent<VRM10SpringBoneColliderGroup>();
                    group.Name = capsule.Bone.name;
                    springBone.ColliderGroups.Add(group);
                    foreach (var spring in springBone.Springs)
                        if (spring.ColliderGroups.Count > 0) spring.ColliderGroups.Add(group);
                }
                var collider = capsule.Bone.gameObject.AddComponent<VRM10SpringBoneCollider>();
                collider.ColliderType = VRM10SpringBoneColliderTypes.Capsule;
                collider.Offset = Vector3.zero;
                collider.Tail = capsule.Tail;
                collider.Radius = capsule.Radius;
                group.Colliders.Add(collider);
                added++;
            }
            return added;
        }

        // Number of collided spring joints whose centre lies inside one of the measured sleeve capsules.
        public static int CountInside(List<Transform> joints, List<Capsule> capsules)
        {
            int inside = 0;
            foreach (var joint in joints)
            {
                Vector3 p = joint.position;
                foreach (var c in capsules)
                {
                    Vector3 a = c.Bone.position;
                    Vector3 b = c.Bone.TransformPoint(c.Tail);
                    Vector3 ab = b - a;
                    float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                    if ((p - (a + ab * t)).magnitude < c.Radius)
                    {
                        inside++;
                        break;
                    }
                }
            }
            return inside;
        }
    }
}
