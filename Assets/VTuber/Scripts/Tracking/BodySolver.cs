using UnityEngine;
using VTuber.App;
using VTuber.Avatar;

namespace VTuber.Tracking
{
    // Turns Vision's 2D body and hand points into avatar-space upper body targets (BodyPose): torso lean and side bend,
    // shoulder shrug, arm joint offsets, palm orientation and finger curl. Everything is measured in shoulder widths so
    // that it does not depend on the distance to the camera or the camera resolution.
    public sealed class BodySolver
    {
        // Confidence a point needs to start being used, and below which it is dropped (hysteresis against flicker).
        const float EnterConfidence = 0.45f;
        const float ExitConfidence = 0.2f;
        // A part that disappears is held for this long before it starts fading to the rest pose.
        const float HoldSeconds = 0.45f;
        const float FadeInSeconds = 0.3f;
        const float FadeOutSeconds = 0.7f;
        // Points closer to the picture border than this (fraction of the width) lose confidence: Vision guesses there.
        const float EdgeMargin = 0.035f;
        // Nominal hand proportions (palm length = wrist to middle finger base = 1).
        const float PalmWidth = 0.75f;
        static readonly float[] SegmentLength =
        {
            0.30f, 0.30f, 0.26f,  // thumb (CMC-MP, MP-IP, IP-tip)
            0.38f, 0.23f, 0.20f,  // index
            0.43f, 0.28f, 0.23f,  // middle
            0.40f, 0.27f, 0.22f,  // ring
            0.31f, 0.19f, 0.19f,  // little
        };

        public BodyPose Pose { get; } = new BodyPose();
        public BodyObservation Last { get; } = new BodyObservation();
        public bool BodyFound { get; private set; }
        public float ShoulderWidthPixels { get; private set; }
        public bool Calibrating => _calibrationFrames >= 0;

        // Observed joint positions in avatar space relative to the shoulder midpoint, in shoulder widths (for the metrics
        // and the camera preview). Index: 0 shoulder, 1 elbow, 2 wrist, 3 middle finger tip; z = 1 when seen this frame.
        public readonly Vector3[] ObservedLeft = new Vector3[4], ObservedRight = new Vector3[4];

        readonly Arm _left = new Arm(true), _right = new Arm(false);
        readonly OneEuroFilter _roll = new OneEuroFilter(1f, 0.3f);
        readonly OneEuroFilter _pitch = new OneEuroFilter(0.6f, 0.3f);
        readonly OneEuroFilter _yaw = new OneEuroFilter(0.5f, 0.2f);
        readonly OneEuroFilter _shrug = new OneEuroFilter(1f, 0.5f);
        readonly OneEuroFilter _scale = new OneEuroFilter(1f, 0.02f);
        float _torsoSeen = 999f;
        bool _torsoTracked;
        float _torsoWeight;
        double _lastTime = -1;

        // Reference (neutral) torso measurements; calibrated with the face, or adapted slowly when not calibrated.
        bool _hasReference;
        float _refWidth, _refX, _refRoll, _refNeck;
        int _calibrationFrames = -1;
        float _calWidth, _calX, _calRoll, _calNeck;
        System.Action<bool> _calibrationDone;

        // The person's arm segment lengths in shoulder widths. Vision's shoulder points sit inside the real shoulder joints,
        // so these are larger than anatomy suggests (about 1.4 and 1.15 in test recordings). Learned from the longest
        // in-plane lengths seen, shrinking slowly so that a single long outlier does not stick.
        float _upperLength = 1.4f, _foreLength = 1.15f;
        public float UpperArmLength => _upperLength;
        public float ForearmLength => _foreLength;

        float _yaw3D, _yaw3DWeight;
        double _last3DTime = -1;

        public void ResetReference(Calibration c)
        {
            _hasReference = c.bodyValid;
            _refWidth = c.shoulderWidth;
            _refX = c.shoulderX;
            _refRoll = c.shoulderRoll;
            _refNeck = c.neckHeight;
        }

        // Collects the neutral torso over the next frames (runs alongside the face calibration).
        public void StartCalibration(System.Action<bool> done)
        {
            _calibrationFrames = 0;
            _calWidth = _calX = _calRoll = _calNeck = 0f;
            _calibrationDone = done;
        }

        public void FinishCalibration(Calibration c)
        {
            if (_calibrationFrames < 0) return;
            int n = _calibrationFrames;
            _calibrationFrames = -1;
            bool ok = n >= 5;
            if (ok)
            {
                c.bodyValid = true;
                c.shoulderWidth = _calWidth / n;
                c.shoulderX = _calX / n;
                c.shoulderRoll = _calRoll / n;
                c.neckHeight = _calNeck / n;
                ResetReference(c);
            }
            _calibrationDone?.Invoke(ok);
            _calibrationDone = null;
        }

        static float EdgeFactor(Vector3 p, int width, int height)
        {
            float m = Mathf.Min(Mathf.Min(p.x, width - p.x), Mathf.Min(p.y, height - p.y)) / (EdgeMargin * width);
            return Mathf.Clamp01(m);
        }

        static float Confidence(Vector3 p, int width, int height) => p.z <= 0f ? 0f : p.z * EdgeFactor(p, width, height);

        public void Observe(BodyObservation o, AppSettings s, float headPitch)
        {
            Last.CopyFrom(o);
            float dt = _lastTime < 0 ? 1f / 30f : Mathf.Clamp((float)(o.Time - _lastTime), 1f / 120f, 0.25f);
            _lastTime = o.Time;
            for (int i = 0; i < 4; i++) ObservedLeft[i].z = ObservedRight[i].z = 0f;

            int w = o.Width, h = o.Height;
            if (w <= 0) return;
            float mx = s.mirror ? 1f : -1f;
            var ls = o[BodyJoint.LeftShoulder];
            var rs = o[BodyJoint.RightShoulder];
            float cl = Confidence(ls, w, h), cr = Confidence(rs, w, h);
            bool shoulders = o.Found && cl > 0.3f && cr > 0.3f;
            BodyFound = shoulders;
            if (!shoulders)
            {
                _left.MissArm();
                _right.MissArm();
                // A hand close to the camera without the shoulders in view still moves the fingers (not the arm).
                if (s.fingersEnabled) ObserveHandsOnly(o, s, mx, w, h, dt);
                else
                {
                    _left.MissHand(dt);
                    _right.MissHand(dt);
                }
                return;
            }

            // Scale: the shoulder width, smoothed. Turning the torso narrows it, so it never drops much below the recent value.
            float width = Vector2.Distance(ls, rs);
            if (!_scale.Initialized) _scale.Reset(width);
            float scaleTarget = Mathf.Max(width, _scale.Value * 0.85f);
            _scale.Filter(scaleTarget, dt);
            float scale = Mathf.Max(8f, _scale.Value);
            ShoulderWidthPixels = scale;
            Vector2 mid = ((Vector2)ls + (Vector2)rs) * 0.5f;
            Vector2 A(Vector3 p) => new Vector2((p.x - mid.x) * mx, p.y - mid.y) / scale;

            // Avatar sides: in mirror mode the avatar's left follows the person's right.
            bool leftFromRight = s.mirror;
            var avL = leftFromRight ? rs : ls;
            var avR = leftFromRight ? ls : rs;
            ObservedLeft[0] = new Vector3(A(avL).x, A(avL).y, 1f);
            ObservedRight[0] = new Vector3(A(avR).x, A(avR).y, 1f);

            ObserveTorso(o, s, ls, rs, mid, scale, w, mx, headPitch, dt);

            // Hands: match the detected hands to the person's arms.
            HandObservation handL = null, handR = null;
            MatchHands(o, w, h, scale, ref handL, ref handR);

            if (s.armsEnabled || s.fingersEnabled)
            {
                ObserveArm(_left, o, leftFromRight, leftFromRight ? handR : handL, s, A, w, h, dt, ObservedLeft);
                ObserveArm(_right, o, !leftFromRight, leftFromRight ? handL : handR, s, A, w, h, dt, ObservedRight);
            }
            else
            {
                _left.Miss(dt);
                _right.Miss(dt);
            }
        }

        void ObserveHandsOnly(BodyObservation o, AppSettings s, float mx, int w, int h, float dt)
        {
            float scale = ShoulderWidthPixels > 8f ? ShoulderWidthPixels : 0.25f * w;
            Vector2 A(Vector3 p) => new Vector2(p.x * mx, p.y) / scale;
            HandObservation personLeft = null, personRight = null;
            foreach (var hand in o.Hands)
            {
                if (!hand.Valid || hand.Chirality == 0 || !HandUsable(hand, w, h)) continue;
                if (hand.Chirality < 0) personLeft ??= hand; else personRight ??= hand;
            }
            bool leftFromRight = s.mirror;
            var forLeft = leftFromRight ? personRight : personLeft;
            var forRight = leftFromRight ? personLeft : personRight;
            if (forLeft != null) ObserveHand(_left, forLeft, A, w, h, s, dt); else _left.MissHand(dt);
            if (forRight != null) ObserveHand(_right, forRight, A, w, h, s, dt); else _right.MissHand(dt);
        }

        void ObserveTorso(BodyObservation o, AppSettings s, Vector3 ls, Vector3 rs, Vector2 mid, float scale, int w, float mx, float headPitch, float dt)
        {
            // Image-frame measurements (independent of the mirror setting, so that the calibration keeps its meaning).
            Vector3 imageLeft = ls.x < rs.x ? ls : rs, imageRight = ls.x < rs.x ? rs : ls;
            float rollImage = Mathf.Atan2(imageRight.y - imageLeft.y, imageRight.x - imageLeft.x) * Mathf.Rad2Deg;
            float widthNorm = scale / w;
            float xNorm = mid.x / w;
            // Eye line height above the shoulders, corrected for the head pitch (looking down lowers the eyes).
            float neck = float.NaN;
            var le = o[BodyJoint.LeftEye];
            var re = o[BodyJoint.RightEye];
            var nose = o[BodyJoint.Nose];
            if (le.z > 0.3f && re.z > 0.3f) neck = ((le.y + re.y) * 0.5f - mid.y) / scale;
            else if (nose.z > 0.3f) neck = (nose.y - mid.y) / scale + 0.12f;
            if (!float.IsNaN(neck)) neck += 0.35f * Mathf.Sin(headPitch * Mathf.Deg2Rad);

            if (_calibrationFrames >= 0 && !float.IsNaN(neck))
            {
                _calibrationFrames++;
                _calWidth += widthNorm;
                _calX += xNorm;
                _calRoll += rollImage;
                _calNeck += neck;
            }
            if (!_hasReference)
            {
                _hasReference = true;
                _refWidth = widthNorm;
                _refX = xNorm;
                _refRoll = rollImage;
                _refNeck = float.IsNaN(neck) ? 0.55f : neck;
            }
            else if (!s.calibration.bodyValid)
            {
                // Without a calibration the neutral posture is learned slowly (about a minute) from the person's average.
                float k = dt / 60f;
                _refWidth = Mathf.Lerp(_refWidth, widthNorm, k);
                _refX = Mathf.Lerp(_refX, xNorm, k);
                _refRoll = Mathf.Lerp(_refRoll, rollImage, k);
                if (!float.IsNaN(neck)) _refNeck = Mathf.Lerp(_refNeck, neck, k);
            }

            float gain = s.upperBodyGain;
            float rollLine = Mathf.DeltaAngle(_refRoll, rollImage) * mx;
            float shift = (xNorm - _refX) * w / scale * mx;
            float rollShift = -Mathf.Asin(Mathf.Clamp(shift / 1.4f, -0.6f, 0.6f)) * Mathf.Rad2Deg;
            float roll = (0.65f * rollLine + 0.35f * rollShift) * gain;
            float closer = widthNorm / Mathf.Max(1e-3f, _refWidth) - 1f;
            float pitch = DeadZone(Mathf.Clamp(closer, -0.3f, 0.4f), 0.04f) * 45f * gain;
            float shrug = float.IsNaN(neck) ? _shrug.Value : Mathf.Clamp(DeadZone(_refNeck - neck, 0.03f) * gain, -0.08f, 0.22f);

            bool fresh = _torsoSeen > HoldSeconds + FadeOutSeconds;
            if (fresh)
            {
                _roll.Reset(roll);
                _pitch.Reset(pitch);
                _shrug.Reset(shrug);
            }
            float smooth = Mathf.Clamp01(s.bodySmoothing);
            _roll.MinCutoff = _pitch.MinCutoff = Mathf.Lerp(3f, 0.4f, smooth);
            _shrug.MinCutoff = Mathf.Lerp(4f, 0.6f, smooth);
            _roll.Filter(Mathf.Clamp(roll, -25f, 25f), dt);
            _pitch.Filter(Mathf.Clamp(pitch, -12f, 20f), dt);
            _shrug.Filter(shrug, dt);
            _torsoSeen = 0f;
            _torsoTracked = true;
        }

        static float DeadZone(float x, float zone) => Mathf.Sign(x) * Mathf.Max(0f, Mathf.Abs(x) - zone);

        // The 3D pose (a few times per second) only contributes the torso twist and the depth of elbows and wrists.
        public void Observe3D(Body3DObservation o, AppSettings s)
        {
            if (!o.Found)
            {
                _yaw3DWeight = 0f;
                return;
            }
            _last3DTime = o.Time;
            var l = o[Body3DJoint.LeftShoulder];
            var r = o[Body3DJoint.RightShoulder];
            float yaw = Mathf.Atan2(l.z - r.z, l.x - r.x) * Mathf.Rad2Deg;
            if (s.mirror) yaw = -yaw;
            float dt = 0.2f;
            if (_yaw3DWeight <= 0f) _yaw.Reset(yaw);
            _yaw.Filter(yaw, dt);
            _yaw3D = _yaw.Value;
            _yaw3DWeight = 1f;

            float width = Vector3.Distance(l, r);
            if (width < 0.05f) return;
            bool leftFromRight = s.mirror;
            Depth(_left, o, leftFromRight, l, r, width);
            Depth(_right, o, !leftFromRight, l, r, width);
        }

        static void Depth(Arm arm, Body3DObservation o, bool personRight, Vector3 l, Vector3 r, float width)
        {
            var shoulder = personRight ? r : l;
            var elbow = o[personRight ? Body3DJoint.RightElbow : Body3DJoint.LeftElbow];
            var wrist = o[personRight ? Body3DJoint.RightWrist : Body3DJoint.LeftWrist];
            var upper = elbow - shoulder;
            var fore = wrist - elbow;
            if (upper.sqrMagnitude < 1e-4f || fore.sqrMagnitude < 1e-4f) return;
            arm.UpperDepth = upper.normalized.z;
            arm.ForeDepth = fore.normalized.z;
            arm.DepthTime = o.Time;
        }

        void MatchHands(BodyObservation o, int w, int h, float scale, ref HandObservation handL, ref HandObservation handR)
        {
            HandObservation a = null, b = null;
            foreach (var hand in o.Hands)
            {
                if (!hand.Valid || hand.Confidence < 0.3f) continue;
                if (a == null) a = hand; else b = hand;
            }
            if (a == null) return;
            float Cost(HandObservation hand, bool personLeft)
            {
                var wrist = o[personLeft ? BodyJoint.LeftWrist : BodyJoint.RightWrist];
                var elbow = o[personLeft ? BodyJoint.LeftElbow : BodyJoint.RightElbow];
                Vector2 hw = hand.Points[HandPoint.Wrist];
                float c;
                if (wrist.z > 0.2f) c = Vector2.Distance(hw, wrist) / scale;
                else if (elbow.z > 0.2f) c = 0.3f + 0.5f * Mathf.Max(0f, Vector2.Distance(hw, elbow) / scale - 0.5f);
                else c = 0.6f;
                int want = personLeft ? -1 : 1;
                if (hand.Chirality != 0 && hand.Chirality != want) c += 0.6f;
                return c;
            }
            const float maxCost = 1.6f;
            if (b == null)
            {
                float toL = Cost(a, true), toR = Cost(a, false);
                if (Mathf.Min(toL, toR) > maxCost) return;
                if (toL <= toR) handL = a; else handR = a;
                return;
            }
            float straight = Cost(a, true) + Cost(b, false);
            float crossed = Cost(b, true) + Cost(a, false);
            var first = straight <= crossed ? a : b;
            var second = straight <= crossed ? b : a;
            if (Cost(first, true) <= maxCost) handL = first;
            if (Cost(second, false) <= maxCost) handR = second;
        }

        delegate Vector2 Mapper(Vector3 p);

        void ObserveArm(Arm arm, BodyObservation o, bool personRight, HandObservation hand, AppSettings s, Mapper A, int w, int h, float dt, Vector3[] observed)
        {
            var shoulder = o[personRight ? BodyJoint.RightShoulder : BodyJoint.LeftShoulder];
            var elbow = o[personRight ? BodyJoint.RightElbow : BodyJoint.LeftElbow];
            var wrist = o[personRight ? BodyJoint.RightWrist : BodyJoint.LeftWrist];
            float ce = Confidence(elbow, w, h);
            float cw = Confidence(wrist, w, h);
            Vector2 sh = A(shoulder);

            // The hand pose finds the wrist more precisely when the hand is visible.
            bool handOk = hand != null && HandUsable(hand, w, h);
            Vector2 wristPos = A(wrist);
            if (handOk)
            {
                var hw = hand.Points[HandPoint.Wrist];
                float ch = Confidence(hw, w, h) * Mathf.Clamp01(hand.Confidence * 1.2f);
                Vector2 hp = A(hw);
                if (cw > 0.2f && Vector2.Distance(hp, wristPos) < 0.6f)
                {
                    float k = ch * 1.5f / (ch * 1.5f + cw);
                    wristPos = Vector2.Lerp(wristPos, hp, k);
                    cw = Mathf.Max(cw, ch);
                }
                else if (ch > cw)
                {
                    wristPos = hp;
                    cw = ch;
                }
            }
            Vector2 e = A(elbow) - sh, wr = wristPos - sh;
            observed[1] = new Vector3(A(elbow).x, A(elbow).y, ce > 0.3f ? 1f : 0f);
            observed[2] = new Vector3(wristPos.x, wristPos.y, cw > 0.3f ? 1f : 0f);

            float smooth = Mathf.Clamp01(s.bodySmoothing);
            arm.Configure(Mathf.Lerp(4f, 0.6f, smooth), Mathf.Lerp(1.2f, 0.25f, smooth));
            arm.ObserveJoints(e, ce, wr, cw, dt);
            if (ce > 0.6f) AdaptLength(ref _upperLength, e.magnitude, 0.9f, 2.2f, dt);
            if (ce > 0.6f && cw > 0.6f) AdaptLength(ref _foreLength, (wr - e).magnitude, 0.7f, 1.9f, dt);

            if (handOk && s.fingersEnabled)
            {
                ObserveHand(arm, hand, A, w, h, s, dt);
                var tip = hand.Points[HandPoint.MiddleTip];
                if (tip.z > 0.3f) observed[3] = new Vector3(A(tip).x, A(tip).y, 1f);
            }
            else arm.MissHand(dt);
        }

        static void AdaptLength(ref float length, float value, float min, float max, float dt)
        {
            if (value > length && value < length * 1.35f) length += (value - length) * Mathf.Min(1f, dt * 1.5f);
            else length -= length * 0.008f * dt;
            length = Mathf.Clamp(length, min, max);
        }

        static bool HandUsable(HandObservation hand, int w, int h)
        {
            if (hand.Confidence < 0.4f) return false;
            int good = 0;
            foreach (var p in hand.Points) if (p.z > 0.25f) good++;
            if (good < 15) return false;
            foreach (int i in PalmPoints)
                if (hand.Points[i].z < 0.25f || EdgeFactor(hand.Points[i], w, h) < 0.5f) return false;
            return true;
        }

        static readonly int[] PalmPoints = { HandPoint.Wrist, HandPoint.IndexMcp, HandPoint.MiddleMcp, HandPoint.RingMcp, HandPoint.LittleMcp };

        void ObserveHand(Arm arm, HandObservation hand, Mapper A, int w, int h, AppSettings s, float dt)
        {
            var pts = arm.HandPoints;
            Vector2 origin = A(hand.Points[HandPoint.Wrist]);
            for (int i = 0; i < HandPoint.Count; i++) pts[i] = A(hand.Points[i]) - origin;

            // Palm frame: the 2D palm is a foreshortened planar quad. Its true size is the least foreshortened of a few
            // directions; the missing depth of each axis follows from its length, and the signs from orthogonality,
            // continuity with the previous frame and a mild preference for fingers pointing towards the camera.
            Vector2 y2 = pts[HandPoint.MiddleMcp];
            Vector2 x2 = pts[HandPoint.IndexMcp] - pts[HandPoint.LittleMcp];
            float palm = Mathf.Max(Mathf.Max(y2.magnitude, x2.magnitude / PalmWidth),
                Mathf.Max(pts[HandPoint.IndexMcp].magnitude / 0.98f, pts[HandPoint.LittleMcp].magnitude / 0.88f));
            if (palm < 1e-4f) return;
            float zy = Mathf.Sqrt(Mathf.Max(0f, palm * palm - y2.sqrMagnitude));
            float zx = Mathf.Sqrt(Mathf.Max(0f, palm * palm * PalmWidth * PalmWidth - x2.sqrMagnitude));
            float best = float.MaxValue;
            Vector3 bestY = default, bestX = default;
            for (int sy = -1; sy <= 1; sy += 2)
            for (int sx = -1; sx <= 1; sx += 2)
            {
                var Y = new Vector3(y2.x, y2.y, sy * zy);
                var X = new Vector3(x2.x, x2.y, sx * zx);
                float ortho = Mathf.Abs(Vector3.Dot(Y, X)) / Mathf.Max(1e-5f, Y.magnitude * X.magnitude);
                float score = ortho * 1.5f + (sy < 0 ? 0.12f * zy / palm : 0f);
                if (arm.HasPalm)
                    score += (Vector3.Angle(Y, arm.PalmY) + Vector3.Angle(X, arm.PalmX)) / 180f;
                if (score < best)
                {
                    best = score;
                    bestY = Y;
                    bestX = X;
                }
            }
            Vector3 fy = bestY.normalized;
            Vector3 fx = (bestX - Vector3.Dot(bestX, fy) * fy).normalized;
            arm.PalmY = fy;
            arm.PalmX = fx;
            arm.HasPalm = true;

            float side = arm.IsLeft ? 1f : -1f;
            Vector3 n = -side * Vector3.Cross(fy, fx).normalized; // towards the palm side (the way fingers curl)
            Vector2 by = fy, bn = n, bx = fx;
            float det = by.x * bn.y - by.y * bn.x;
            float planeWeight = Mathf.Clamp01((Mathf.Abs(det) - 0.25f) / 0.4f);
            float detX = by.x * bx.y - by.y * bx.x;

            for (int f = 0; f < 5; f++)
            {
                int b0 = HandPoint.Finger(f, 0);
                float c = 1f;
                for (int k = 0; k < 4; k++) c = Mathf.Min(c, hand.Points[b0 + k].z);
                arm.FingerConfidence[f] = c;
                if (f == 0)
                {
                    ThumbAngles(arm, pts, by, bx, detX, palm);
                    continue;
                }
                float prev = 0f;
                for (int k = 0; k < 3; k++)
                {
                    Vector2 v = pts[b0 + k + 1] - pts[b0 + k];
                    float length = SegmentLength[f * 3 + k] * palm;
                    // Seen in its bending plane, the angle is direct; seen face-on (palm towards the camera) the bend
                    // only shortens the segment, so its length gives the angle.
                    float along = Vector2.Dot(v, by) / Mathf.Max(1e-5f, by.sqrMagnitude);
                    float fromLength = Mathf.Acos(Mathf.Clamp(along / Mathf.Max(1e-5f, length), -1f, 1f)) * Mathf.Rad2Deg;
                    float phi = fromLength;
                    if (planeWeight > 0f)
                    {
                        float a = (v.x * bn.y - v.y * bn.x) / det;
                        float bb = (by.x * v.y - by.y * v.x) / det;
                        phi = Mathf.Lerp(fromLength, Mathf.Atan2(bb, a) * Mathf.Rad2Deg, planeWeight);
                    }
                    float flex = Mathf.DeltaAngle(prev, phi);
                    prev = phi;
                    arm.RawCurl[f * 3 + k] = flex;
                }
                // The last joint follows the middle one in real fingers; this steadies the noisy tip.
                arm.RawCurl[f * 3 + 2] = 0.5f * arm.RawCurl[f * 3 + 2] + 0.5f * 0.67f * arm.RawCurl[f * 3 + 1];
                arm.RawCurl[f * 3] = Mathf.Clamp(arm.RawCurl[f * 3], -10f, 90f);
                arm.RawCurl[f * 3 + 1] = Mathf.Clamp(arm.RawCurl[f * 3 + 1], 0f, 105f);
                arm.RawCurl[f * 3 + 2] = Mathf.Clamp(arm.RawCurl[f * 3 + 2], 0f, 80f);

                // Spread: direction of the first segment within the palm plane.
                Vector2 v0 = pts[b0 + 1] - pts[b0];
                float spread = 0f;
                if (Mathf.Abs(detX) > 0.2f)
                {
                    float a = (v0.x * bx.y - v0.y * bx.x) / detX;
                    float g = (by.x * v0.y - by.y * v0.x) / detX;
                    spread = Mathf.Atan2(g, Mathf.Max(1e-4f, a)) * Mathf.Rad2Deg;
                }
                arm.RawSpread[f] = spread;
            }
            // Spread is relative to the middle finger (the rest pose has parallel fingers).
            float middle = arm.RawSpread[2];
            arm.RawSpread[1] = Mathf.Clamp(arm.RawSpread[1] - middle, -10f, 25f);
            arm.RawSpread[3] = Mathf.Clamp(arm.RawSpread[3] - middle, -20f, 10f);
            arm.RawSpread[4] = Mathf.Clamp(arm.RawSpread[4] - middle, -35f, 10f);
            arm.RawSpread[2] = 0f;

            float smooth = Mathf.Clamp01(s.handSmoothing);
            arm.ObserveHand(Mathf.Lerp(6f, 1f, smooth), Mathf.Lerp(0.05f, 0.008f, smooth), hand.Confidence, planeWeight, s.fingerGain, dt);
        }

        static void ThumbAngles(Arm arm, Vector2[] pts, Vector2 by, Vector2 bx, float detX, float palm)
        {
            // How far the thumb tip is from the index finger base, within the palm plane: far = open, near = folded.
            Vector2 v = pts[HandPoint.ThumbTip] - pts[HandPoint.IndexMcp];
            float d = v.magnitude;
            if (Mathf.Abs(detX) > 0.2f)
            {
                float a = (v.x * bx.y - v.y * bx.x) / detX;
                float g = (by.x * v.y - by.y * v.x) / detX;
                d = Mathf.Sqrt(a * a + g * g);
            }
            float curl = Mathf.Clamp01((0.95f - d / palm) / 0.65f);
            Vector2 s1 = pts[HandPoint.Finger(0, 2)] - pts[HandPoint.Finger(0, 1)];
            Vector2 s2 = pts[HandPoint.Finger(0, 3)] - pts[HandPoint.Finger(0, 2)];
            float ip = Mathf.Clamp(Vector2.Angle(s1, s2), 0f, 80f);
            arm.RawCurl[0] = curl * 40f;
            arm.RawCurl[1] = curl * 35f;
            arm.RawCurl[2] = Mathf.Max(curl * 30f, ip * 0.8f);
            // Abduction: angle of the thumb away from the index finger, in the image.
            Vector2 thumb = pts[HandPoint.ThumbTip] - pts[HandPoint.ThumbCmc];
            arm.RawSpread[0] = Mathf.Clamp(Vector2.Angle(thumb, by) - 30f, -20f, 35f);
        }

        public void Update(AppSettings s, float dt, double now)
        {
            _torsoSeen += dt;
            if (_torsoTracked && _torsoSeen > HoldSeconds) _torsoTracked = false;
            float torsoTarget = _torsoTracked && s.upperBodyEnabled ? 1f : 0f;
            _torsoWeight = MoveWeight(_torsoWeight, torsoTarget, dt);
            if (_last3DTime >= 0 && now - _last3DTime > 1.0) _yaw3DWeight = Mathf.MoveTowards(_yaw3DWeight, 0f, dt);

            var p = Pose;
            p.TorsoWeight = Smooth(_torsoWeight);
            p.Roll = _roll.Value;
            p.Pitch = _pitch.Value;
            p.Yaw = Mathf.Clamp(_yaw3D * s.upperBodyGain, -30f, 30f) * _yaw3DWeight;
            p.ShrugLeft = p.ShrugRight = _shrug.Value;
            _left.Update(p.Left, s, dt, now, _upperLength, _foreLength);
            _right.Update(p.Right, s, dt, now, _upperLength, _foreLength);
        }

        static float MoveWeight(float w, float target, float dt) =>
            Mathf.MoveTowards(w, target, target > w ? dt / FadeInSeconds : dt / FadeOutSeconds);

        static float Smooth(float x) => x * x * (3f - 2f * x);

        sealed class Arm
        {
            public readonly bool IsLeft;
            public readonly Vector2[] HandPoints = new Vector2[HandPoint.Count];
            public readonly float[] RawCurl = new float[15];
            public readonly float[] RawSpread = new float[5];
            public readonly float[] FingerConfidence = new float[5];
            public Vector3 PalmY, PalmX;
            public bool HasPalm;
            public float UpperDepth, ForeDepth;
            public double DepthTime = -1;

            readonly OneEuroFilter _ex = new OneEuroFilter(1.5f, 0.5f), _ey = new OneEuroFilter(1.5f, 0.5f);
            readonly OneEuroFilter _wx = new OneEuroFilter(1.5f, 0.5f), _wy = new OneEuroFilter(1.5f, 0.5f);
            readonly OneEuroFilter[] _palm = new OneEuroFilter[6];
            readonly OneEuroFilter[] _curl = new OneEuroFilter[15];
            readonly OneEuroFilter[] _spread = new OneEuroFilter[5];
            readonly OneEuroFilter _ed = new OneEuroFilter(1f, 0.2f), _wd = new OneEuroFilter(1f, 0.2f);
            bool _wristTracked, _elbowTracked, _handTracked;
            float _wristSeen = 999f, _elbowSeen = 999f, _handSeen = 999f;
            int _wristEnter, _elbowEnter, _handEnter;
            float _weight, _elbowWeight, _handWeight, _fingerWeight;
            double _usedDepthTime = -1;
            float _depthWeight;

            public Arm(bool left)
            {
                IsLeft = left;
                for (int i = 0; i < _palm.Length; i++) _palm[i] = new OneEuroFilter(3f, 0.02f);
                for (int i = 0; i < _curl.Length; i++) _curl[i] = new OneEuroFilter(3f, 0.02f);
                for (int i = 0; i < _spread.Length; i++) _spread[i] = new OneEuroFilter(2f, 0.02f);
            }

            public void Configure(float minCutoff, float beta)
            {
                _ex.MinCutoff = _ey.MinCutoff = _wx.MinCutoff = _wy.MinCutoff = minCutoff;
                _ex.Beta = _ey.Beta = _wx.Beta = _wy.Beta = beta;
            }

            public void Miss(float dt)
            {
                MissArm();
                MissHand(dt);
            }

            public void MissArm() => _wristEnter = _elbowEnter = 0;

            public void MissHand(float dt) => _handEnter = 0;

            // Hysteresis: a joint must be seen confidently on two observations to start, and is dropped only when its
            // confidence stays low; while held, the last filtered position stays.
            static bool Track(ref bool tracked, ref int enter, ref float seen, float confidence)
            {
                if (confidence >= EnterConfidence) enter++;
                else enter = 0;
                if (!tracked && enter >= 2) tracked = true;
                if (tracked && confidence >= ExitConfidence)
                {
                    seen = 0f;
                    return true;
                }
                return false;
            }

            public void ObserveJoints(Vector2 elbow, float ce, Vector2 wrist, float cw, float dt)
            {
                bool freshW = _wristSeen > HoldSeconds + FadeOutSeconds || !_wristTracked;
                bool freshE = _elbowSeen > HoldSeconds + FadeOutSeconds || !_elbowTracked;
                if (Track(ref _wristTracked, ref _wristEnter, ref _wristSeen, cw))
                {
                    if (freshW) { _wx.Reset(wrist.x); _wy.Reset(wrist.y); }
                    float q = Mathf.Clamp(cw, 0.3f, 1f);
                    _wx.Filter(wrist.x, dt, q);
                    _wy.Filter(wrist.y, dt, q);
                }
                if (Track(ref _elbowTracked, ref _elbowEnter, ref _elbowSeen, ce))
                {
                    if (freshE) { _ex.Reset(elbow.x); _ey.Reset(elbow.y); }
                    float q = Mathf.Clamp(ce, 0.3f, 1f);
                    _ex.Filter(elbow.x, dt, q);
                    _ey.Filter(elbow.y, dt, q);
                }
            }

            public void ObserveHand(float minCutoff, float beta, float confidence, float planeWeight, float gain, float dt)
            {
                bool fresh = _handSeen > HoldSeconds + FadeOutSeconds || !_handTracked;
                if (!Track(ref _handTracked, ref _handEnter, ref _handSeen, confidence)) return;
                float q = Mathf.Clamp(confidence, 0.3f, 1f);
                for (int i = 0; i < 3; i++)
                {
                    _palm[i].MinCutoff = _palm[i + 3].MinCutoff = minCutoff;
                    _palm[i].Beta = _palm[i + 3].Beta = beta;
                    if (fresh) { _palm[i].Reset(PalmY[i]); _palm[i + 3].Reset(PalmX[i]); }
                    _palm[i].Filter(PalmY[i], dt, q);
                    _palm[i + 3].Filter(PalmX[i], dt, q);
                }
                for (int f = 0; f < 5; f++)
                {
                    // A finger seen poorly moves little; the face-on length estimate is noisier, so it is trusted less.
                    float fq = q * Mathf.Clamp(FingerConfidence[f] * 1.4f, 0.15f, 1f) * Mathf.Lerp(0.6f, 1f, planeWeight);
                    for (int k = 0; k < 3; k++)
                    {
                        var c = _curl[f * 3 + k];
                        c.MinCutoff = minCutoff;
                        c.Beta = beta * 20f;
                        float target = RawCurl[f * 3 + k] * gain;
                        if (fresh) c.Reset(target);
                        c.Filter(target, dt, fq);
                    }
                    var sp = _spread[f];
                    sp.MinCutoff = minCutoff * 0.7f;
                    sp.Beta = beta * 20f;
                    if (fresh) sp.Reset(RawSpread[f]);
                    sp.Filter(RawSpread[f], dt, fq);
                }
            }

            public void Update(ArmPose p, AppSettings s, float dt, double now, float upperLength, float foreLength)
            {
                _wristSeen += dt;
                _elbowSeen += dt;
                _handSeen += dt;
                if (_wristTracked && _wristSeen > HoldSeconds) _wristTracked = false;
                if (_elbowTracked && _elbowSeen > HoldSeconds) _elbowTracked = false;
                if (_handTracked && _handSeen > HoldSeconds) { _handTracked = false; HasPalm = false; }

                bool arms = s.armsEnabled;
                _weight = MoveWeight(_weight, arms && _wristTracked ? 1f : 0f, dt);
                _elbowWeight = MoveWeight(_elbowWeight, arms && _elbowTracked ? 1f : 0f, dt);
                bool hand = s.fingersEnabled && _handTracked;
                _handWeight = MoveWeight(_handWeight, hand && arms ? 1f : 0f, dt);
                _fingerWeight = MoveWeight(_fingerWeight, hand ? 1f : 0f, dt);

                p.Weight = Smooth(_weight);
                p.ElbowWeight = Smooth(_elbowWeight);
                var elbow = new Vector2(_ex.Value, _ey.Value);
                var wrist = new Vector2(_wx.Value, _wy.Value);
                p.Elbow = elbow / upperLength;
                p.Forearm = (wrist - elbow) / foreLength;
                p.Wrist = wrist / (upperLength + foreLength);

                // Depth hint from the 3D pose: smoothed, and dropped if it is more than a second old.
                if (DepthTime >= 0 && DepthTime != _usedDepthTime)
                {
                    if (_usedDepthTime < 0 || _depthWeight <= 0f) { _ed.Reset(UpperDepth); _wd.Reset(ForeDepth); }
                    _ed.Filter(UpperDepth, 0.2f);
                    _wd.Filter(ForeDepth, 0.2f);
                    _usedDepthTime = DepthTime;
                    _depthWeight = 1f;
                }
                if (DepthTime < 0 || now - DepthTime > 1.0) _depthWeight = Mathf.MoveTowards(_depthWeight, 0f, dt * 2f);
                p.DepthWeight = TrackingTuning.BodyDepth3D ? _depthWeight : 0f;
                p.UpperDepth = _ed.Value;
                p.ForeDepth = _wd.Value;

                p.HandWeight = Smooth(_handWeight);
                p.FingerWeight = Smooth(_fingerWeight);
                if (_palm[0].Initialized)
                {
                    var fy = new Vector3(_palm[0].Value, _palm[1].Value, _palm[2].Value).normalized;
                    var fx = new Vector3(_palm[3].Value, _palm[4].Value, _palm[5].Value);
                    fx = (fx - Vector3.Dot(fx, fy) * fy).normalized;
                    if (fy.sqrMagnitude > 0.5f && fx.sqrMagnitude > 0.5f)
                    {
                        p.HandForward = fy;
                        p.HandAcross = fx;
                    }
                }
                for (int i = 0; i < 15; i++) p.Curl[i] = _curl[i].Initialized ? _curl[i].Value : 0f;
                for (int i = 0; i < 5; i++) p.Spread[i] = _spread[i].Initialized ? _spread[i].Value : 0f;
            }
        }
    }
}
