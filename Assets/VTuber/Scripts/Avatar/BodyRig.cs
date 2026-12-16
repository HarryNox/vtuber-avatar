using System;
using System.Collections.Generic;
using UnityEngine;
using VTuber.App;
using VTuber.Tracking;

namespace VTuber.Avatar
{
    // Puts the tracked arms, hands and fingers onto the avatar's normalized (control rig) bones. All math is done in the
    // avatar root's space (x = the avatar's right, y = up, z = forward); in the normalized rig every bone's rest rotation
    // equals the root's, so rest-space axes are also each bone's local axes.
    //
    // The camera only gives the image-plane position of the elbow and wrist. The depth of each segment follows from its
    // length; its sign (towards or away from the camera) is chosen among the candidates by a plausibility score: hands in
    // front of the body, elbows that bend naturally, no hand inside the torso or head, agreement with the 3D pose hint,
    // and continuity with the previous frame. A two-bone IK then keeps the avatar's own bone lengths, and the hands and
    // forearms are pushed out of the torso and head.
    public sealed class BodyRig
    {
        const float UpperSpeed = 540f, LowerSpeed = 720f, HandSpeed = 900f, FingerSpeed = 1400f; // degrees per second
        const float SmoothTime = 0.035f;

        Transform _root;
        readonly Side _left = new Side(true), _right = new Side(false);
        readonly List<(Transform bone, Vector3 a, Vector3 b, float radius)> _torso = new List<(Transform, Vector3, Vector3, float)>();
        Transform _headBone;
        Vector3 _headCenter;
        float _headRadius;
        public float ShoulderWidth { get; private set; } = 0.3f;
        public bool Ready { get; private set; }

        // Metrics (test mode): last frame's values.
        public float MinClearance { get; private set; }
        public float MaxAngularSpeed { get; private set; }

        public Side Left => _left;
        public Side Right => _right;

        // bone: the control rig bones that are driven; realBone: the model's own bones, in whose space the capsules and the
        // head sphere were measured. Both coincide in position at load time, so the shapes are moved onto the control bones.
        public void Setup(Transform root, Func<HumanBodyBones, Transform> bone, Func<HumanBodyBones, Transform> realBone,
            List<SpringColliderFitter.Capsule> capsules, Vector3 headCenterLocal, float headRadius)
        {
            _root = root;
            _torso.Clear();
            foreach (var id in new[] { HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest })
            {
                Transform real = realBone(id), control = bone(id);
                if (real == null || control == null || capsules == null) continue;
                foreach (var c in capsules)
                    if (c.Bone == real)
                        _torso.Add((control, control.InverseTransformPoint(real.TransformPoint(c.Offset)),
                            control.InverseTransformPoint(real.TransformPoint(c.Tail)), c.Radius));
            }
            _headBone = bone(HumanBodyBones.Head);
            var realHead = realBone(HumanBodyBones.Head);
            _headCenter = _headBone != null && realHead != null ? _headBone.InverseTransformPoint(realHead.TransformPoint(headCenterLocal)) : Vector3.zero;
            _headRadius = realHead != null ? headRadius : 0f;
            Ready = _left.Setup(this, bone) & _right.Setup(this, bone);
            var l = bone(HumanBodyBones.LeftUpperArm);
            var r = bone(HumanBodyBones.RightUpperArm);
            if (l != null && r != null) ShoulderWidth = Vector3.Distance(l.position, r.position);
        }

        public void Clear()
        {
            Ready = false;
            _torso.Clear();
        }

        Vector3 P(Transform t) => _root.InverseTransformPoint(t.position);
        Quaternion R(Transform t) => Quaternion.Inverse(_root.rotation) * t.rotation;

        // Signed distance (metres, root space) from a point to the torso and head surfaces; negative inside.
        public float Clearance(Vector3 p, out Vector3 normal)
        {
            float best = float.MaxValue;
            normal = Vector3.forward;
            foreach (var (b, oa, ob, radius) in _torso)
            {
                Vector3 a = _root.InverseTransformPoint(b.TransformPoint(oa));
                Vector3 c = _root.InverseTransformPoint(b.TransformPoint(ob));
                Vector3 ab = c - a;
                float t = Mathf.Clamp01(Vector3.Dot(p - a, ab) / Mathf.Max(1e-6f, ab.sqrMagnitude));
                Vector3 d = p - (a + ab * t);
                float dist = d.magnitude - radius;
                if (dist < best)
                {
                    best = dist;
                    normal = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.forward;
                }
            }
            if (_headBone != null && _headRadius > 0f)
            {
                Vector3 hc = _root.InverseTransformPoint(_headBone.TransformPoint(_headCenter));
                Vector3 d = p - hc;
                float dist = d.magnitude - _headRadius;
                if (dist < best)
                {
                    best = dist;
                    normal = d.sqrMagnitude > 1e-8f ? d.normalized : Vector3.forward;
                }
            }
            return best;
        }

        public void Apply(BodyPose pose, AppSettings s, float dt)
        {
            if (!Ready) return;
            MinClearance = float.MaxValue;
            MaxAngularSpeed = 0f;
            _left.Apply(this, pose.Left, s, dt);
            _right.Apply(this, pose.Right, s, dt);
        }

        static Vector3 TwoBoneIK(Vector3 s, Vector3 target, Vector3 pole, float a, float b, out Vector3 wrist)
        {
            Vector3 d = target - s;
            float dist = Mathf.Clamp(d.magnitude, Mathf.Abs(a - b) + 1e-3f, (a + b) * 0.999f);
            Vector3 dir = d.sqrMagnitude > 1e-10f ? d.normalized : Vector3.down;
            wrist = s + dir * dist;
            float x = (a * a - b * b + dist * dist) / (2f * dist);
            float h = Mathf.Sqrt(Mathf.Max(0f, a * a - x * x));
            Vector3 p = pole - s;
            Vector3 perp = p - Vector3.Dot(p, dir) * dir;
            if (perp.sqrMagnitude < 1e-10f) perp = Vector3.Cross(dir, Vector3.right);
            return s + dir * x + perp.normalized * h;
        }

        static float Smoothstep(float x) => x * x * (3f - 2f * x);

        public sealed class Side
        {
            public readonly bool IsLeft;
            readonly float _sign; // +1 left, -1 right
            Transform _shoulder, _upper, _lower, _hand;
            readonly Transform[] _fingers = new Transform[15];
            readonly Vector3[] _curlAxis = new Vector3[15], _spreadAxis = new Vector3[15];
            Vector3 _restUpper, _restLower, _hinge, _handDir, _handAcross, _outward;
            float _a, _b, _handLength, _foreRadius;
            Quaternion _qUpper = Quaternion.identity, _qLower = Quaternion.identity, _qHand = Quaternion.identity;
            readonly Quaternion[] _qFingers = new Quaternion[15];
            Quaternion _lastUpper, _lastLower, _lastHand;
            bool _active, _fingersActive, _hasLast;
            Vector3 _lastHinge;
            float _zUpper, _zFore;
            bool _hasZ;

            // Metrics, normalised by the avatar's arm length, relative to this side's shoulder joint (root space x, y).
            public Vector2 Elbow, Wrist, Tip;
            public float ArmLength => _a + _b;
            public float UpperFraction => _a / Mathf.Max(1e-4f, _a + _b);
            public float Clearance { get; private set; }

            public Side(bool left)
            {
                IsLeft = left;
                _sign = left ? 1f : -1f;
            }

            public bool Setup(BodyRig rig, Func<HumanBodyBones, Transform> bone)
            {
                _shoulder = bone(IsLeft ? HumanBodyBones.LeftShoulder : HumanBodyBones.RightShoulder);
                _upper = bone(IsLeft ? HumanBodyBones.LeftUpperArm : HumanBodyBones.RightUpperArm);
                _lower = bone(IsLeft ? HumanBodyBones.LeftLowerArm : HumanBodyBones.RightLowerArm);
                _hand = bone(IsLeft ? HumanBodyBones.LeftHand : HumanBodyBones.RightHand);
                _active = _fingersActive = _hasLast = _hasZ = false;
                if (_upper == null || _lower == null || _hand == null) return false;
                Vector3 u = rig.P(_upper), l = rig.P(_lower), h = rig.P(_hand);
                _a = Vector3.Distance(u, l);
                _b = Vector3.Distance(l, h);
                if (_a < 1e-3f || _b < 1e-3f) return false;
                _restUpper = (l - u).normalized;
                _restLower = (h - l).normalized;
                _hinge = Vector3.Cross(_restUpper, Vector3.forward).normalized;
                _outward = new Vector3(-_sign, 0f, 0f);
                _foreRadius = 0.035f;

                int first = (int)(IsLeft ? HumanBodyBones.LeftThumbProximal : HumanBodyBones.RightThumbProximal);
                for (int i = 0; i < 15; i++) _fingers[i] = bone((HumanBodyBones)(first + i));
                var middle = _fingers[6];
                var index = _fingers[3];
                var little = _fingers[12];
                _handDir = middle != null ? (rig.P(middle) - h).normalized : _restLower;
                _handLength = middle != null ? Vector3.Distance(rig.P(middle), h) * 2.1f : _b * 0.7f;
                Vector3 across = index != null && little != null ? rig.P(index) - rig.P(little) : Vector3.forward;
                across -= Vector3.Dot(across, _handDir) * _handDir;
                _handAcross = across.sqrMagnitude > 1e-8f ? across.normalized : Vector3.forward;
                Vector3 palm = -_sign * Vector3.Cross(_handDir, _handAcross).normalized; // the way the fingers curl

                for (int i = 0; i < 15; i++)
                {
                    var t = _fingers[i];
                    if (t == null) continue;
                    Vector3 dir;
                    var child = i % 3 < 2 ? _fingers[i + 1] : null;
                    if (child != null) dir = (rig.P(child) - rig.P(t)).normalized;
                    else if (i % 3 == 2 && _fingers[i - 1] != null) dir = (rig.P(t) - rig.P(_fingers[i - 1])).normalized;
                    else dir = _handDir;
                    if (i < 3)
                    {
                        // Thumb: the base swings across the palm towards the little finger; the joints bend towards the palm.
                        Vector3 across2 = (palm - 0.6f * _handAcross).normalized;
                        _curlAxis[i] = i == 0 ? Vector3.Cross(dir, across2).normalized : Vector3.Cross(dir, palm).normalized;
                        _spreadAxis[i] = Vector3.Cross(dir, _handAcross).normalized;
                    }
                    else
                    {
                        _curlAxis[i] = Vector3.Cross(dir, palm).normalized;
                        _spreadAxis[i] = Vector3.Cross(dir, _handAcross).normalized;
                    }
                }
                return true;
            }

            public void Apply(BodyRig rig, ArmPose p, AppSettings s, float dt)
            {
                Vector3 S = rig.P(_upper);
                Quaternion restUpper = _upper.localRotation, restLower = _lower.localRotation, restHand = _hand.localRotation;
                Vector3 restE = rig.P(_lower), restW = rig.P(_hand);
                float w = p.Weight;

                if (w > 1e-3f)
                {
                    SolveArm(rig, p, s, S, restE, restW, out var E, out var W);
                    Vector3 u = (E - S) / _a, f = (W - E) / _b;
                    float bend = Vector3.Angle(u, f);
                    Vector3 n = Vector3.Cross(u, f);
                    Vector3 keep = _hasLast ? _lastHinge - Vector3.Dot(_lastHinge, u) * u : Vector3.Cross(u, Vector3.forward);
                    if (keep.sqrMagnitude < 1e-6f) keep = Vector3.Cross(u, Vector3.up);
                    keep.Normalize();
                    if (n.sqrMagnitude < 1e-8f) n = keep;
                    else n = Vector3.Slerp(keep, n.normalized, Mathf.Clamp01(bend / 15f)).normalized;
                    _lastHinge = n;
                    _hasLast = true;

                    Quaternion upperRoot = Quaternion.LookRotation(u, n) * Quaternion.Inverse(Quaternion.LookRotation(_restUpper, _hinge));
                    // The forearm in the upper arm's frame; the hinge stays the same axis, so only the elbow bends.
                    Vector3 fLocal = Quaternion.Inverse(upperRoot) * f;
                    Quaternion lowerLocal = Quaternion.LookRotation(fLocal, _hinge) * Quaternion.Inverse(Quaternion.LookRotation(_restLower, _hinge));
                    Quaternion handLocal = restHand;
                    if (p.HandWeight > 1e-3f && p.HandForward.sqrMagnitude > 0.5f)
                    {
                        Quaternion handRoot = Quaternion.LookRotation(p.HandForward, p.HandAcross) *
                                              Quaternion.Inverse(Quaternion.LookRotation(_handDir, _handAcross));
                        Quaternion lowerRoot = upperRoot * lowerLocal;
                        Quaternion rel = Quaternion.Inverse(lowerRoot) * handRoot;
                        // Forearm pronation: half of the hand's twist goes to the forearm, as in a real arm.
                        float twist = TwistAngle(rel, _restLower);
                        float foreTwist = Mathf.Clamp(twist * 0.5f, -70f, 70f);
                        lowerLocal = lowerLocal * Quaternion.AngleAxis(foreTwist, _restLower);
                        lowerRoot = upperRoot * lowerLocal;
                        rel = LimitWrist(Quaternion.Inverse(lowerRoot) * handRoot, _restLower);
                        handLocal = Quaternion.Slerp(restHand, rel, p.HandWeight);
                    }
                    Quaternion parent = _shoulder != null ? rig.R(_shoulder) : rig.R(_upper.parent);
                    Quaternion upperLocal = Quaternion.Inverse(parent) * upperRoot;

                    if (!_active)
                    {
                        _qUpper = restUpper;
                        _qLower = restLower;
                        _qHand = restHand;
                        _active = true;
                    }
                    _qUpper = Follow(_qUpper, Quaternion.Slerp(restUpper, upperLocal, w), UpperSpeed, dt);
                    _qLower = Follow(_qLower, Quaternion.Slerp(restLower, lowerLocal, w), LowerSpeed, dt);
                    _qHand = Follow(_qHand, Quaternion.Slerp(restHand, handLocal, w), HandSpeed, dt);
                    _upper.localRotation = _qUpper;
                    _lower.localRotation = _qLower;
                    _hand.localRotation = _qHand;
                    // Smoothing and the blend from the rest pose can lag into the body: fix the pose actually shown.
                    if (TrackingTuning.BodyCollision) ApplyCollision(rig, S, dt);
                }
                else
                {
                    _active = false;
                    _hasZ = false;
                    _fixUpper = _fixHand = Quaternion.identity;
                }

                ApplyFingers(p, dt);
                Measure(rig, S, dt);
            }

            void SolveArm(BodyRig rig, ArmPose p, AppSettings s, Vector3 S, Vector3 restE, Vector3 restW, out Vector3 E, out Vector3 W)
            {
                float gain = s.armGain;
                Vector3 pole = S + (Vector3.down + _outward * 0.6f + Vector3.back * 0.3f).normalized * _a;
                // Wrist only (elbow not seen): the hand sits at a natural reach in front of the shoulder.
                Vector2 w2 = Amplify(p.Wrist * (_a + _b), restW - S, gain);
                float reach = 0.82f * (_a + _b);
                float zw = Mathf.Sqrt(Mathf.Max(0f, reach * reach - w2.sqrMagnitude));
                if (p.DepthWeight > 0f) zw = Mathf.Lerp(zw, Mathf.Abs(zw) * Mathf.Sign(p.UpperDepth * _a + p.ForeDepth * _b + 1e-4f), p.DepthWeight);
                Vector3 Ww = S + new Vector3(w2.x, w2.y, zw);
                Vector3 Ew = TwoBoneIK(S, Ww, pole, _a, _b, out Ww);

                Vector3 Et = Ew, Wt = Ww;
                if (p.ElbowWeight > 1e-3f)
                {
                    Vector2 e2 = Amplify(p.Elbow * _a, restE - S, gain);
                    Vector2 f2 = Amplify(p.Forearm * _b, restW - restE, gain);
                    if (e2.magnitude > _a) e2 = e2.normalized * _a;
                    if (f2.magnitude > _b) f2 = f2.normalized * _b;
                    float ze = Mathf.Sqrt(Mathf.Max(0f, _a * _a - e2.sqrMagnitude));
                    float zf = Mathf.Sqrt(Mathf.Max(0f, _b * _b - f2.sqrMagnitude));
                    float best = float.MaxValue;
                    float bestE = ze, bestF = zf;
                    for (int se = 1; se >= -1; se -= 2)
                    for (int sf = 1; sf >= -1; sf -= 2)
                    {
                        float zE = se * ze, zF = sf * zf;
                        if ((se < 0 && ze < 1e-4f) || (sf < 0 && zf < 1e-4f)) continue;
                        float score = Score(rig, p, S, e2, f2, zE, zF);
                        if (score < best)
                        {
                            best = score;
                            bestE = zE;
                            bestF = zF;
                        }
                    }
                    _zUpper = bestE;
                    _zFore = bestF;
                    _hasZ = true;
                    Et = S + new Vector3(e2.x, e2.y, bestE);
                    Wt = Et + new Vector3(f2.x, f2.y, bestF);
                }
                W = Vector3.Lerp(Ww, Wt, p.ElbowWeight);
                Vector3 poleTarget = Vector3.Lerp(Ew, Et, p.ElbowWeight);

                if (TrackingTuning.BodyCollision) Resolve(rig, p, S, ref W, ref poleTarget);
                E = TwoBoneIK(S, W, poleTarget, _a, _b, out W);
                if (TrackingTuning.BodyCollision)
                {
                    // The IK can move the elbow back into the torso: push the pole out and solve once more.
                    Vector3 mid = (E + W) * 0.5f;
                    float ce = rig.Clearance(E, out var ne);
                    float cm = rig.Clearance(mid, out var nm);
                    float need = _foreRadius * 0.6f;
                    if (ce < need || cm < need)
                    {
                        Vector3 push = (ce < cm ? ne : nm) * (need - Mathf.Min(ce, cm) + 0.01f);
                        E = TwoBoneIK(S, W, E + push * 2f, _a, _b, out W);
                    }
                }
            }

            static Vector2 Amplify(Vector2 tracked, Vector3 rest, float gain) =>
                Mathf.Approximately(gain, 1f) ? tracked : (Vector2)rest + (tracked - (Vector2)rest) * gain;

            float Score(BodyRig rig, ArmPose p, Vector3 S, Vector2 e2, Vector2 f2, float zE, float zF)
            {
                float score = 0.5f * Mathf.Max(0f, -zE) / _a + 0.9f * Mathf.Max(0f, -zF) / _b;
                if (p.DepthWeight > 0f)
                    score += p.DepthWeight * (Mathf.Abs(zE / _a - p.UpperDepth) + Mathf.Abs(zF / _b - p.ForeDepth));
                if (_hasZ) score += 0.4f * (Mathf.Abs(zE - _zUpper) / _a + Mathf.Abs(zF - _zFore) / _b);
                Vector3 E = S + new Vector3(e2.x, e2.y, zE);
                Vector3 W = E + new Vector3(f2.x, f2.y, zF);
                if (rig.Clearance(W, out _) < 0f) score += 1.5f;
                if (rig.Clearance((E + W) * 0.5f, out _) < 0f) score += 1f;
                // Elbows point down, out or back; an arm hanging down with the elbow pointing up is not natural.
                Vector3 u = (E - S) / _a, f = (W - E) / _b;
                Vector3 bendDir = -(f - Vector3.Dot(f, u) * u);
                if (bendDir.sqrMagnitude > 1e-4f && u.y < 0f)
                    score += 0.8f * Mathf.Max(0f, bendDir.normalized.y - 0.3f);
                return score;
            }

            void Resolve(BodyRig rig, ArmPose p, Vector3 S, ref Vector3 W, ref Vector3 pole)
            {
                for (int i = 0; i < 3; i++)
                {
                    Vector3 handDir = (W - pole).normalized;
                    if (p.HandWeight > 1e-3f && p.HandForward.sqrMagnitude > 0.5f)
                        handDir = Vector3.Slerp(handDir, p.HandForward.normalized, p.HandWeight);
                    Vector3 handCenter = W + handDir * (_handLength * 0.35f);
                    float cw = rig.Clearance(W, out var nw) - 0.02f;
                    float ch = rig.Clearance(handCenter, out var nh) - 0.025f;
                    if (cw >= 0f && ch >= 0f) break;
                    if (cw < ch) W += nw * -cw;
                    else W += nh * -ch;
                }
                float cp = rig.Clearance(pole, out var np);
                if (cp < _foreRadius) pole += np * (_foreRadius - cp);
            }

            Quaternion _fixUpper = Quaternion.identity, _fixHand = Quaternion.identity;
            const float FixSpeed = 360f;

            // The correction that keeps the arm out of the body changes at a limited speed, so the arm slides along the
            // body instead of snapping; only a deep remaining penetration is removed at once.
            void ApplyCollision(BodyRig rig, Vector3 S, float dt)
            {
                Quaternion upper = _upper.rotation, handLocal = _hand.localRotation;
                Depenetrate(rig, S, 0.004f);
                Quaternion needUpper = _upper.rotation * Quaternion.Inverse(upper);
                Quaternion needHand = Quaternion.Inverse(handLocal) * _hand.localRotation;
                float step = dt > 0f ? FixSpeed * dt : 360f;
                _fixUpper = Quaternion.RotateTowards(_fixUpper, needUpper, step);
                _fixHand = Quaternion.RotateTowards(_fixHand, needHand, step);
                _upper.rotation = _fixUpper * upper;
                _hand.localRotation = handLocal * _fixHand;
                Depenetrate(rig, S, -0.015f);
            }

            // Pushes the shown arm out of the torso and head: the hand turns away if only the hand is inside,
            // otherwise the whole arm swings out about the shoulder. Only the shown pose changes, not the smoothed
            // state, so the correction follows the smoothed motion continuously instead of fighting it.
            // The elbow is left to the pole push of the solver: swinging the arm for a point that close to the
            // shoulder would throw the hand far.
            void Depenetrate(BodyRig rig, Vector3 S, float margin)
            {
                for (int i = 0; i < 4; i++)
                {
                    Vector3 E = rig.P(_lower), W = rig.P(_hand);
                    Vector3 hc = W + (rig.R(_hand) * _handDir) * (_handLength * 0.35f);
                    float cM = rig.Clearance((E + W) * 0.5f, out var nM) - margin;
                    float cW = rig.Clearance(W, out var nW) - margin;
                    float cH = rig.Clearance(hc, out var nH) - margin;
                    float arm = Mathf.Min(cM, cW);
                    if (arm >= 0f && cH >= 0f) return;
                    if (arm >= 0f)
                    {
                        Vector3 target = hc + nH * (-cH + Mathf.Max(0.002f, margin + 0.002f));
                        Quaternion fix = Quaternion.FromToRotation(hc - W, target - W);
                        _hand.rotation = rig._root.rotation * fix * rig.R(_hand);
                        continue;
                    }
                    Vector3 pt, n;
                    float c;
                    if (cM <= cW) { pt = (E + W) * 0.5f; n = nM; c = cM; }
                    else { pt = W; n = nW; c = cW; }
                    Vector3 moved = pt + n * (-c + Mathf.Max(0.002f, margin + 0.002f));
                    Quaternion swing = Quaternion.FromToRotation(pt - S, moved - S);
                    _upper.rotation = rig._root.rotation * swing * rig.R(_upper);
                }
            }

            // Twist of a rotation about an axis (swing-twist decomposition), in degrees.
            static float TwistAngle(Quaternion q, Vector3 axis)
            {
                Vector3 r = new Vector3(q.x, q.y, q.z);
                Vector3 proj = Vector3.Dot(r, axis) * axis;
                var twist = new Quaternion(proj.x, proj.y, proj.z, q.w);
                float len = Mathf.Sqrt(twist.x * twist.x + twist.y * twist.y + twist.z * twist.z + twist.w * twist.w);
                if (len < 1e-6f) return 0f;
                twist = new Quaternion(twist.x / len, twist.y / len, twist.z / len, twist.w / len);
                twist.ToAngleAxis(out float angle, out Vector3 ax);
                if (angle > 180f) angle -= 360f;
                return Vector3.Dot(ax, axis) >= 0f ? angle : -angle;
            }

            // Keeps the wrist within anatomical limits: bend up to 75 degrees, remaining twist up to 50.
            static Quaternion LimitWrist(Quaternion q, Vector3 axis)
            {
                float twist = TwistAngle(q, axis);
                Quaternion twistQ = Quaternion.AngleAxis(twist, axis);
                Quaternion swing = q * Quaternion.Inverse(twistQ);
                swing.ToAngleAxis(out float angle, out Vector3 ax);
                if (angle > 180f) angle -= 360f;
                if (Mathf.Abs(angle) > 75f) swing = Quaternion.AngleAxis(Mathf.Sign(angle) * 75f, ax);
                return swing * Quaternion.AngleAxis(Mathf.Clamp(twist, -50f, 50f), axis);
            }

            static Quaternion Follow(Quaternion current, Quaternion target, float speed, float dt)
            {
                if (dt <= 0f) return target;
                Quaternion smoothed = Quaternion.Slerp(current, target, 1f - Mathf.Exp(-dt / SmoothTime));
                return Quaternion.RotateTowards(current, smoothed, speed * dt);
            }

            void ApplyFingers(ArmPose p, float dt)
            {
                float w = p.FingerWeight;
                if (w <= 1e-3f)
                {
                    _fingersActive = false;
                    return;
                }
                for (int i = 0; i < 15; i++)
                {
                    var t = _fingers[i];
                    if (t == null) continue;
                    Quaternion rest = t.localRotation;
                    Quaternion tracked = Quaternion.AngleAxis(p.Curl[i], _curlAxis[i]);
                    if (i % 3 == 0) tracked = Quaternion.AngleAxis(p.Spread[i / 3], _spreadAxis[i]) * tracked;
                    if (!_fingersActive) _qFingers[i] = rest;
                    _qFingers[i] = Follow(_qFingers[i], Quaternion.Slerp(rest, tracked, w), FingerSpeed, dt);
                    t.localRotation = _qFingers[i];
                }
                _fingersActive = true;
            }

            void Measure(BodyRig rig, Vector3 S, float dt)
            {
                Vector3 E = rig.P(_lower), W = rig.P(_hand);
                Vector3 tip = W + (rig.R(_hand) * _handDir) * (_handLength * 0.95f);
                var middleDistal = _fingers[8];
                if (middleDistal != null) tip = rig.P(middleDistal) + (rig.R(middleDistal) * _handDir) * (_handLength * 0.12f);
                float len = _a + _b;
                Elbow = new Vector2(E.x - S.x, E.y - S.y) / len;
                Wrist = new Vector2(W.x - S.x, W.y - S.y) / len;
                Tip = new Vector2(tip.x - S.x, tip.y - S.y) / len;

                Vector3 handCenter = W + (rig.R(_hand) * _handDir) * (_handLength * 0.35f);
                Clearance = Mathf.Min(Mathf.Min(rig.Clearance(W, out _), rig.Clearance(handCenter, out _)),
                    rig.Clearance((E + W) * 0.5f, out _));
                rig.MinClearance = Mathf.Min(rig.MinClearance, Clearance);

                // Angular speed of the arm joints themselves (local rotations, so torso motion does not count).
                Quaternion ru = _upper.localRotation, rl = _lower.localRotation, rh = _hand.localRotation;
                if (dt > 0f && _lastUpper.w != 0f)
                {
                    float speed = Mathf.Max(Quaternion.Angle(ru, _lastUpper), Mathf.Max(Quaternion.Angle(rl, _lastLower), Quaternion.Angle(rh, _lastHand))) / dt;
                    rig.MaxAngularSpeed = Mathf.Max(rig.MaxAngularSpeed, speed);
                }
                _lastUpper = ru;
                _lastLower = rl;
                _lastHand = rh;
            }
        }
    }
}
