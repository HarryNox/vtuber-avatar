using System.Collections.Generic;
using UniVRM10;
using UnityEngine;

namespace VTuber.Avatar
{
    // Many models ship body colliders that are much thinner than their clothes, so hair sinks into a thick sweater
    // or sleeves. This measures the skinned mesh around the torso and arm bones in the rest pose and adds capsule
    // colliders that follow the visible surface. The model file itself is never changed.
    public static class SpringColliderFitter
    {
        public struct Capsule
        {
            public Transform Bone;
            public Vector3 Offset;
            public Vector3 Tail;
            public float Radius;
        }

        static readonly (HumanBodyBones bone, HumanBodyBones child)[] Limbs =
        {
            (HumanBodyBones.LeftShoulder, HumanBodyBones.LeftUpperArm),
            (HumanBodyBones.RightShoulder, HumanBodyBones.RightUpperArm),
            (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm),
            (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm),
            (HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand),
            (HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand),
        };

        static readonly HumanBodyBones[] Torso = { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest };

        public static List<Capsule> Measure(Vrm10Instance instance)
        {
            var result = new List<Capsule>();
            var renderers = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var points = new List<Vector3>();
            var values = new List<float>();

            foreach (var (boneId, childId) in Limbs)
            {
                if (!instance.TryGetBoneTransform(boneId, out var bone) || bone == null) continue;
                if (!instance.TryGetBoneTransform(childId, out var child) || child == null) continue;
                Vector3 tail = bone.InverseTransformPoint(child.position);
                float lengthSq = tail.sqrMagnitude;
                if (lengthSq < 1e-6f) continue;
                CollectLocal(renderers, bone, points);
                if (points.Count < 24) continue;
                values.Clear();
                foreach (var p in points)
                {
                    float t = Mathf.Clamp01(Vector3.Dot(p, tail) / lengthSq);
                    values.Add((p - tail * t).magnitude);
                }
                float radius = Quantile(values, 0.85f) + 0.008f;
                result.Add(new Capsule { Bone = bone, Offset = Vector3.zero, Tail = tail, Radius = Mathf.Clamp(radius, 0.01f, 0.2f) });
            }

            // The torso cross-section is wider than it is deep, so it is covered by a left-right capsule whose radius
            // is the front-back half depth (a stadium shape), one per spine bone.
            foreach (var boneId in Torso)
            {
                if (!instance.TryGetBoneTransform(boneId, out var bone) || bone == null) continue;
                CollectLocal(renderers, bone, points);
                if (points.Count < 48) continue;
                var root = instance.transform;
                var world = new List<Vector3>(points.Count);
                foreach (var p in points) world.Add(root.InverseTransformPoint(bone.TransformPoint(p)));
                values.Clear(); foreach (var p in world) values.Add(p.x);
                float minX = Quantile(values, 0.03f), maxX = Quantile(values, 0.97f);
                values.Clear(); foreach (var p in world) values.Add(p.y);
                float y = Quantile(values, 0.5f);
                values.Clear(); foreach (var p in world) values.Add(p.z);
                float z = (Quantile(values, 0.1f) + Quantile(values, 0.9f)) * 0.5f;
                values.Clear(); foreach (var p in world) values.Add(Mathf.Abs(p.z - z));
                float radius = Mathf.Clamp(Quantile(values, 0.85f) + 0.008f, 0.03f, 0.25f);
                float cx = (minX + maxX) * 0.5f;
                float half = Mathf.Max(0f, (maxX - minX) * 0.5f - radius);
                Vector3 a = bone.InverseTransformPoint(root.TransformPoint(new Vector3(cx - half, y, z)));
                Vector3 b = bone.InverseTransformPoint(root.TransformPoint(new Vector3(cx + half, y, z)));
                result.Add(new Capsule { Bone = bone, Offset = a, Tail = b, Radius = radius });
            }
            return result;
        }

        // A sphere around the head mesh (face and the hair skinned to the head), in the head bone's local space.
        public static bool MeasureHead(Vrm10Instance instance, out Vector3 center, out float radius)
        {
            center = Vector3.zero;
            radius = 0f;
            if (!instance.TryGetBoneTransform(HumanBodyBones.Head, out var head) || head == null) return false;
            var points = new List<Vector3>();
            CollectLocal(instance.GetComponentsInChildren<SkinnedMeshRenderer>(true), head, points);
            if (points.Count < 48) return false;
            var values = new List<float>();
            for (int axis = 0; axis < 3; axis++)
            {
                values.Clear();
                foreach (var p in points) values.Add(p[axis]);
                center[axis] = (Quantile(values, 0.05f) + Quantile(values, 0.95f)) * 0.5f;
            }
            values.Clear();
            foreach (var p in points) values.Add((p - center).magnitude);
            radius = Mathf.Clamp(Quantile(values, 0.8f), 0.05f, 0.2f);
            return true;
        }

        // Rest-pose positions, in the bone's local space, of the vertices mainly skinned to the bone.
        static void CollectLocal(SkinnedMeshRenderer[] renderers, Transform bone, List<Vector3> points)
        {
            points.Clear();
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
                    if (w.boneIndex0 == index && w.weight0 >= 0.5f) points.Add(bind.MultiplyPoint3x4(vertices[i]));
                }
            }
        }

        static float Quantile(List<float> values, float q)
        {
            values.Sort();
            return values[Mathf.Clamp((int)(values.Count * q), 0, values.Count - 1)];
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
                if (capsule.Radius <= existing + 0.005f && capsule.Offset == Vector3.zero) continue;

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
                collider.Offset = capsule.Offset;
                collider.Tail = capsule.Tail;
                collider.Radius = capsule.Radius;
                group.Colliders.Add(collider);
                added++;
            }
            return added;
        }

        // Number of collided spring joints whose centre lies inside one of the measured clothing capsules.
        public static int CountInside(List<Transform> joints, List<Capsule> capsules)
        {
            int inside = 0;
            foreach (var joint in joints)
            {
                Vector3 p = joint.position;
                foreach (var c in capsules)
                {
                    Vector3 a = c.Bone.TransformPoint(c.Offset);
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
