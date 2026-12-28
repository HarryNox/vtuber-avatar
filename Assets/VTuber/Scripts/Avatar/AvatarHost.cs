using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UniGLTF;
using UnityEngine;
using UniVRM10;
using UniVRM10.FastSpringBones;
using VTuber.App;

namespace VTuber.Avatar
{
    public enum Emotion { Neutral, Happy, Angry, Sad, Relaxed, Surprised }

    public sealed class AvatarHost : MonoBehaviour
    {
        public Vrm10Instance Instance { get; private set; }
        public string LoadedPath { get; private set; } = "";
        public string Title { get; private set; } = "";
        public bool Loading { get; private set; }
        public string Error { get; private set; } = "";
        public event Action Loaded;

        public Emotion Emotion { get; set; }
        public float EmotionBlendSeconds = 0.25f;

        static readonly ExpressionKey[] EmotionKeys =
        {
            ExpressionKey.Neutral, ExpressionKey.Happy, ExpressionKey.Angry, ExpressionKey.Sad, ExpressionKey.Relaxed, ExpressionKey.Surprised,
        };
        readonly float[] _emotionWeights = new float[EmotionKeys.Length];
        readonly HashSet<ExpressionKey> _availableExpressions = new HashSet<ExpressionKey>(ExpressionKey.Comparer);
        bool _separateBlink;

        readonly List<(SkinnedMeshRenderer renderer, int index, float scale)> _browUp = new List<(SkinnedMeshRenderer, int, float)>();
        readonly List<(SkinnedMeshRenderer renderer, int index, float scale)> _browDown = new List<(SkinnedMeshRenderer, int, float)>();
        bool _useSurprisedForBrow;

        Transform _hips, _spine, _chest, _upperChest, _neck, _head;
        Transform _leftShoulder, _rightShoulder, _leftUpperArm, _rightUpperArm, _leftLowerArm, _rightLowerArm, _leftHand, _rightHand;
        readonly List<(Transform bone, float side, int segment, bool thumb)> _fingers = new List<(Transform, float, int, bool)>();
        Transform _realHead;
        Quaternion _headRest = Quaternion.identity;
        float _headHeight = 1.4f;
        float _loadedTime;

        int _loadVersion;

        // True while the file read is waiting on macOS (typically the "Documents folder" permission prompt).
        public bool WaitingForFileAccess { get; private set; }
        public bool FileAccessDenied { get; private set; }

        public Vector3 HeadPosition => _realHead != null ? _realHead.position : transform.position + Vector3.up * _headHeight;
        public float HeadHeight => _headHeight;
        public bool HasAvatar => Instance != null;

        public async Task<bool> LoadAsync(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                Error = "VRMファイルが指定されていません";
                return false;
            }
            int version = ++_loadVersion;
            Loading = true;
            Error = "";

            // macOS may hold the read until the user answers the "Documents folder" privacy prompt (or refuse it),
            // so the file is read off the main thread and the app keeps running while it waits.
            var read = Task.Run(() => File.ReadAllBytes(path));
            if (await Task.WhenAny(read, Task.Delay(400)) != read)
            {
                WaitingForFileAccess = true;
                try { await read; } catch { }
                WaitingForFileAccess = false;
            }
            if (version != _loadVersion) return false;
            if (read.IsFaulted || read.IsCanceled)
            {
                Loading = false;
                var e = read.Exception?.GetBaseException();
                FileAccessDenied = e is UnauthorizedAccessException || (e is IOException && e.Message.Contains("not permitted"));
                Error = e is FileNotFoundException || e is DirectoryNotFoundException
                    ? "VRMファイルが見つかりません: " + Platform.ShortPath(path)
                    : FileAccessDenied
                        ? "VRMファイルを読む許可がありません（" + Path.GetFileName(path) + "）。" + Platform.FileAccessHelp
                        : "VRMファイルを読めませんでした: " + Platform.ShortPath(e?.Message);
                return false;
            }
            FileAccessDenied = false;

            Vrm10Instance loaded = null;
            try
            {
                loaded = await Vrm10.LoadBytesAsync(read.Result, canLoadVrm0X: true,
                    controlRigGenerationOption: ControlRigGenerationOption.Generate,
                    showMeshes: false,
                    awaitCaller: new RuntimeOnlyAwaitCaller());
            }
            catch (Exception e)
            {
                Error = "VRMを読み込めませんでした: " + Platform.ShortPath(e.Message);
                Debug.LogException(e);
            }
            if (version != _loadVersion)
            {
                if (loaded != null) Destroy(loaded.gameObject);
                return false;
            }
            Loading = false;
            if (loaded == null)
            {
                if (string.IsNullOrEmpty(Error)) Error = "VRMを読み込めませんでした（対応していない形式の可能性があります）";
                return false;
            }

            Unload();
            Instance = loaded;
            LoadedPath = path;
            Title = ReadTitle(loaded, path);
            Setup(loaded);
            Loaded?.Invoke();
            return true;
        }

        public void Unload()
        {
            if (Instance == null) return;
            var go = Instance.gameObject;
            Instance = null;
            _browUp.Clear();
            _browDown.Clear();
            _fingers.Clear();
            _springJoints.Clear();
            _springRest.Clear();
            _sleeves = null;
            _armCapsules = null;
            Rig.Clear();
            _availableExpressions.Clear();
            Destroy(go);
            Resources.UnloadUnusedAssets();
        }

        static string ReadTitle(Vrm10Instance instance, string path)
        {
            var meta = instance.Vrm != null ? instance.Vrm.Meta : null;
            if (meta != null && !string.IsNullOrEmpty(meta.Name)) return meta.Name;
            return Path.GetFileNameWithoutExtension(path);
        }

        void Setup(Vrm10Instance instance)
        {
            var go = instance.gameObject;
            go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            instance.UpdateType = Vrm10Instance.UpdateTypes.None;
            instance.LookAtTargetType = VRM10ObjectLookAt.LookAtTargetTypes.YawPitchValue;
            instance.DrawLookAtGizmo = false;

            var gltf = go.GetComponent<RuntimeGltfInstance>();
            if (gltf != null)
            {
                gltf.EnableUpdateWhenOffscreen();
                gltf.ShowMeshes();
            }
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                r.receiveShadows = true;
            }

            var rig = instance.Runtime.ControlRig;
            Transform Bone(HumanBodyBones b) => rig.GetBoneTransform(b);
            _hips = Bone(HumanBodyBones.Hips);
            _spine = Bone(HumanBodyBones.Spine);
            _chest = Bone(HumanBodyBones.Chest);
            _upperChest = Bone(HumanBodyBones.UpperChest);
            _neck = Bone(HumanBodyBones.Neck);
            _head = Bone(HumanBodyBones.Head);
            _leftShoulder = Bone(HumanBodyBones.LeftShoulder);
            _rightShoulder = Bone(HumanBodyBones.RightShoulder);
            _leftUpperArm = Bone(HumanBodyBones.LeftUpperArm);
            _rightUpperArm = Bone(HumanBodyBones.RightUpperArm);
            _leftLowerArm = Bone(HumanBodyBones.LeftLowerArm);
            _rightLowerArm = Bone(HumanBodyBones.RightLowerArm);
            _leftHand = Bone(HumanBodyBones.LeftHand);
            _rightHand = Bone(HumanBodyBones.RightHand);
            for (int b = (int)HumanBodyBones.LeftThumbProximal; b <= (int)HumanBodyBones.RightLittleDistal; b++)
            {
                var t = Bone((HumanBodyBones)b);
                if (t == null) continue;
                bool left = b <= (int)HumanBodyBones.LeftLittleDistal;
                int local = (b - (int)HumanBodyBones.LeftThumbProximal) % 15;
                _fingers.Add((t, left ? 1f : -1f, local % 3, local < 3));
            }

            instance.TryGetBoneTransform(HumanBodyBones.Head, out _realHead);
            if (_realHead != null) _headRest = Quaternion.Inverse(transform.rotation) * _realHead.rotation;
            _headHeight = _realHead != null ? _realHead.position.y - transform.position.y : 1.4f;

            foreach (var key in instance.Runtime.Expression.ExpressionKeys)
                _availableExpressions.Add(key);
            _separateBlink = _availableExpressions.Contains(ExpressionKey.BlinkLeft) && _availableExpressions.Contains(ExpressionKey.BlinkRight);

            FindBrowShapes(go);
            SetupSprings(instance);
            SpringColliderFitter.MeasureHead(instance, out var headCenter, out var headRadius);
            HeadRadius = headRadius;
            Transform RealBone(HumanBodyBones b) => instance.TryGetBoneTransform(b, out var t) ? t : null;
            Rig.Setup(go.transform, Bone, RealBone, _sleeves, headCenter, headRadius);
            Array.Clear(_emotionWeights, 0, _emotionWeights.Length);
            _loadedTime = Time.time;
        }

        public static bool FitSleeveColliders = true;
        readonly List<Transform> _springJoints = new List<Transform>();
        readonly List<Quaternion> _springRest = new List<Quaternion>();
        List<SpringColliderFitter.Capsule> _sleeves, _armCapsules;

        public int AddedColliders { get; private set; }
        public BodyRig Rig { get; } = new BodyRig();
        public float HeadRadius { get; private set; }

        void SetupSprings(Vrm10Instance instance)
        {
            FastSpringBoneService.Instance.UpdateType = FastSpringBoneService.UpdateTypes.Manual;
            _sleeves = SpringColliderFitter.Measure(instance);
            var armBones = new HashSet<Transform>();
            foreach (var b in new[] { HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder, HumanBodyBones.LeftUpperArm,
                         HumanBodyBones.RightUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm })
                if (instance.TryGetBoneTransform(b, out var t)) armBones.Add(t);
            _armCapsules = _sleeves.FindAll(c => armBones.Contains(c.Bone));
            AddedColliders = FitSleeveColliders ? SpringColliderFitter.Apply(instance, _sleeves) : 0;
            if (AddedColliders > 0) instance.Runtime.SpringBone.ReconstructSpringBone();
            foreach (var spring in instance.SpringBone.Springs)
            {
                if (spring.ColliderGroups.Count == 0) continue;
                foreach (var joint in spring.Joints)
                {
                    if (joint == null) continue;
                    _springJoints.Add(joint.transform);
                    _springRest.Add(joint.transform.localRotation);
                }
            }
        }

        // Mean rotation of the collided spring joints (hair etc.) away from their rest pose, in degrees.
        public float SpringDeviation
        {
            get
            {
                if (_springJoints.Count == 0) return 0f;
                float sum = 0f;
                for (int i = 0; i < _springJoints.Count; i++)
                    sum += Quaternion.Angle(_springJoints[i].localRotation, _springRest[i]);
                return sum / _springJoints.Count;
            }
        }

        public int SpringJointsInsideSleeves => _sleeves == null ? 0 : SpringColliderFitter.CountInside(_springJoints, _sleeves);
        public int SpringJointsInsideArms => _armCapsules == null ? 0 : SpringColliderFitter.CountInside(_springJoints, _armCapsules);
        public int SpringJointCount => _springJoints.Count;

        void FindBrowShapes(GameObject root)
        {
            _browUp.Clear();
            _browDown.Clear();
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var mesh = smr.sharedMesh;
                if (mesh == null) continue;
                for (int i = 0; i < mesh.blendShapeCount; i++)
                {
                    string n = mesh.GetBlendShapeName(i).ToLowerInvariant();
                    if (n.Contains("brw_surprised") || n == "browinnerup" || n.EndsWith("browinnerup") || n.Contains("browouterup"))
                        _browUp.Add((smr, i, n.Contains("browouterup") ? 0.6f : 1f));
                    else if (n.Contains("brw_angry") || n.Contains("browdown"))
                        _browDown.Add((smr, i, 1f));
                }
            }
            _useSurprisedForBrow = _browUp.Count == 0 && _availableExpressions.Contains(ExpressionKey.Surprised);
        }

        public void Apply(in AvatarPose pose, BodyPose body, AppSettings s, float time, float dt)
        {
            if (Instance == null) return;
            var runtime = Instance.Runtime;

            float breath = Mathf.Sin(time * 2f * Mathf.PI / 4.6f) * s.breathing;
            float breathIn = (breath + s.breathing) * 0.5f;
            float idle = s.idleMotion;
            float n1 = (Mathf.PerlinNoise(time * 0.13f, 0.3f) - 0.5f) * 2f;
            float n2 = (Mathf.PerlinNoise(0.7f, time * 0.11f) - 0.5f) * 2f;
            float n3 = (Mathf.PerlinNoise(time * 0.17f, 5.1f) - 0.5f) * 2f;
            float headNoise = Mathf.Lerp(1f, 0.35f, pose.TrackingWeight) * idle;

            float yaw = pose.HeadYaw + n1 * 1.6f * headNoise;
            float pitch = pose.HeadPitch + n2 * 1.2f * headNoise;
            float roll = pose.HeadRoll + n3 * 1.0f * headNoise;

            float follow = Mathf.Clamp01(s.bodyFollow);
            // With the shoulders tracked, their measured tilt and lean replace the estimate from the face position, and
            // the torso follows the head less (the measured posture already contains most of it).
            float bw = body != null ? body.TorsoWeight : 0f;
            float bodyYaw = yaw * follow * (1f - 0.5f * bw) + (body != null ? body.Yaw * bw : 0f) + n1 * 1.2f * idle;
            float bodyRoll = roll * follow * 0.5f * (1f - 0.6f * bw) + Mathf.Lerp(pose.LeanRoll, body != null ? body.Roll : 0f, bw) + n3 * 0.6f * idle;
            float bodyPitch = pitch * follow * 0.25f + Mathf.Lerp(pose.LeanPitch, body != null ? body.Pitch : 0f, bw);

            bool hasUpperChest = _upperChest != null;
            bool hasChest = _chest != null;
            float wSpine = hasChest ? 0.4f : 1f;
            float wChest = hasChest ? (hasUpperChest ? 0.35f : 0.6f) : 0f;
            float wUpper = hasUpperChest ? 0.25f : 0f;

            SetRotation(_spine, bodyPitch * wSpine - breath * 0.5f, bodyYaw * wSpine, bodyRoll * wSpine);
            SetRotation(_chest, bodyPitch * wChest - breath * 0.9f, bodyYaw * wChest, bodyRoll * wChest);
            SetRotation(_upperChest, bodyPitch * wUpper - breath * 0.5f, bodyYaw * wUpper, bodyRoll * wUpper);

            float headYaw = yaw - bodyYaw;
            float headRoll = roll - bodyRoll;
            float headPitch = pitch - bodyPitch + breath * 0.6f;
            if (_neck != null)
            {
                SetRotation(_neck, headPitch * 0.35f, headYaw * 0.35f, headRoll * 0.35f);
                SetRotation(_head, headPitch * 0.65f, headYaw * 0.65f, headRoll * 0.65f);
            }
            else
            {
                SetRotation(_head, headPitch, headYaw, headRoll);
            }

            float shoulderLift = breathIn * 1.4f;
            float shrugL = body != null ? ShrugDegrees(_leftShoulder, _leftUpperArm, body.ShrugLeft) * bw : 0f;
            float shrugR = body != null ? ShrugDegrees(_rightShoulder, _rightUpperArm, body.ShrugRight) * bw : 0f;
            if (_leftShoulder != null) _leftShoulder.localRotation = Quaternion.AngleAxis(-(shoulderLift + shrugL), Vector3.forward);
            if (_rightShoulder != null) _rightShoulder.localRotation = Quaternion.AngleAxis(shoulderLift + shrugR, Vector3.forward);

            float arm = s.armAngle - shoulderLift + n2 * 0.8f * idle;
            float forward = 9f + breath * 0.6f;
            if (_leftUpperArm != null) _leftUpperArm.localRotation = Quaternion.AngleAxis(arm, Vector3.forward) * Quaternion.AngleAxis(forward, Vector3.up);
            if (_rightUpperArm != null) _rightUpperArm.localRotation = Quaternion.AngleAxis(-arm, Vector3.forward) * Quaternion.AngleAxis(-forward, Vector3.up);
            if (_leftLowerArm != null) _leftLowerArm.localRotation = Quaternion.AngleAxis(s.elbowBend, Vector3.up);
            if (_rightLowerArm != null) _rightLowerArm.localRotation = Quaternion.AngleAxis(-s.elbowBend, Vector3.up);
            if (_leftHand != null) _leftHand.localRotation = Quaternion.AngleAxis(6f, Vector3.forward) * Quaternion.AngleAxis(-8f, Vector3.right);
            if (_rightHand != null) _rightHand.localRotation = Quaternion.AngleAxis(-6f, Vector3.forward) * Quaternion.AngleAxis(-8f, Vector3.right);
            foreach (var (bone, side, segment, thumb) in _fingers)
            {
                if (thumb)
                    bone.localRotation = Quaternion.AngleAxis(side * (segment == 0 ? 8f : 10f), Vector3.up);
                else
                    bone.localRotation = Quaternion.AngleAxis(side * (segment == 0 ? 12f : segment == 1 ? 18f : 12f), Vector3.forward);
            }

            if (body != null) Rig.Apply(body, s, dt);

            float emotionRate = EmotionBlendSeconds > 0f ? dt / EmotionBlendSeconds : 1f;
            for (int i = 0; i < EmotionKeys.Length; i++)
                _emotionWeights[i] = Mathf.MoveTowards(_emotionWeights[i], (int)Emotion == i && i != 0 ? 1f : 0f, emotionRate);
            float emotionTotal = 0f;
            for (int i = 1; i < EmotionKeys.Length; i++) emotionTotal = Mathf.Max(emotionTotal, _emotionWeights[i]);

            var expression = runtime.Expression;
            for (int i = 1; i < EmotionKeys.Length; i++)
                if (i != (int)Emotion.Surprised || !_useSurprisedForBrow) expression.SetWeight(EmotionKeys[i], _emotionWeights[i]);

            float blinkL = pose.BlinkLeft, blinkR = pose.BlinkRight;
            float mouthScale = 1f - emotionTotal * 0.3f;
            if (_separateBlink)
            {
                expression.SetWeight(ExpressionKey.Blink, 0f);
                expression.SetWeight(ExpressionKey.BlinkLeft, blinkL);
                expression.SetWeight(ExpressionKey.BlinkRight, blinkR);
            }
            else
            {
                expression.SetWeight(ExpressionKey.Blink, Mathf.Max(blinkL, blinkR));
            }
            expression.SetWeight(ExpressionKey.Aa, pose.Aa * mouthScale);
            expression.SetWeight(ExpressionKey.Ih, pose.Ih * mouthScale);
            expression.SetWeight(ExpressionKey.Ou, pose.Ou * mouthScale);
            expression.SetWeight(ExpressionKey.Ee, pose.Ee * mouthScale);
            expression.SetWeight(ExpressionKey.Oh, pose.Oh * mouthScale);

            float browUp = Mathf.Clamp01(pose.BrowUp) * (1f - emotionTotal);
            float browDown = Mathf.Clamp01(-pose.BrowUp) * (1f - emotionTotal);
            if (_useSurprisedForBrow)
            {
                float surprised = Mathf.Max(_emotionWeights[(int)Emotion.Surprised], browUp * 0.35f);
                expression.SetWeight(ExpressionKey.Surprised, surprised);
            }

            runtime.LookAt.SetYawPitchManually(pose.LookYaw, pose.LookPitch);
            runtime.Process();
            FastSpringBoneService.Instance.ManualUpdate(Mathf.Clamp(dt, 0f, 0.1f));

            foreach (var (r, index, scale) in _browUp) r.SetBlendShapeWeight(index, browUp * scale * 100f);
            foreach (var (r, index, scale) in _browDown) r.SetBlendShapeWeight(index, browDown * scale * 100f);
        }

        // Clavicle rotation that lifts the shoulder joint by the tracked shrug (shoulder widths of the person).
        float ShrugDegrees(Transform shoulder, Transform upperArm, float shrug)
        {
            if (shoulder == null || upperArm == null || Mathf.Abs(shrug) < 1e-4f) return 0f;
            float clavicle = Vector3.Distance(shoulder.position, upperArm.position);
            if (clavicle < 1e-3f) return 0f;
            float rise = shrug * Rig.ShoulderWidth * 0.8f;
            return Mathf.Asin(Mathf.Clamp(rise / clavicle, -0.35f, 0.6f)) * Mathf.Rad2Deg;
        }

        static void SetRotation(Transform t, float pitch, float yaw, float roll)
        {
            if (t != null) t.localRotation = Quaternion.Euler(pitch, yaw, roll);
        }

        public float SecondsSinceLoad => Time.time - _loadedTime;

        // Actual head bone rotation relative to its rest pose, as (pitch, yaw, roll) in avatar space.
        public Vector3 HeadBoneAngles
        {
            get
            {
                if (_realHead == null) return Vector3.zero;
                var q = Quaternion.Inverse(transform.rotation) * _realHead.rotation * Quaternion.Inverse(_headRest);
                var e = q.eulerAngles;
                return new Vector3(Mathf.DeltaAngle(0, e.x), Mathf.DeltaAngle(0, e.y), Mathf.DeltaAngle(0, e.z));
            }
        }

        public float ActualWeight(ExpressionKey key)
        {
            if (Instance == null) return 0f;
            return Instance.Runtime.Expression.ActualWeights.TryGetValue(key, out var w) ? w : 0f;
        }
    }
}
