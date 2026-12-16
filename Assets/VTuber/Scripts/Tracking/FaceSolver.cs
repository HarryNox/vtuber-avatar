using UnityEngine;
using VTuber.App;
using VTuber.Avatar;

namespace VTuber.Tracking
{
    // Turns raw observations into smoothed, calibrated avatar-space targets.
    public sealed class FaceSolver
    {
        public float LostSeconds { get; private set; } = 999f;
        public bool Tracking => _trackingWeight > 0.5f;
        public float TrackingWeight => _trackingWeight;
        public FaceObservation LastObservation { get; private set; }
        public float RawEyeLeft { get; private set; }
        public float RawEyeRight { get; private set; }
        public float CameraMouthOpen { get; private set; }
        public float CameraMouthWide { get; private set; }
        public bool Calibrating => _calibrationRemaining > 0f;

        const float LostDelay = 0.35f;
        const float MaxReliableRoll = 50f;
        const float MaxReliableYaw = 65f;
        const float OutputSmoothTime = 0.055f;
        const float ReturnSeconds = 0.9f;

        readonly OneEuroFilter _yaw = new OneEuroFilter(1.5f, 0.02f);
        readonly OneEuroFilter _pitch = new OneEuroFilter(1.5f, 0.02f);
        readonly OneEuroFilter _roll = new OneEuroFilter(1.5f, 0.02f);
        readonly OneEuroFilter _leanX = new OneEuroFilter(0.8f, 0.5f);
        readonly OneEuroFilter _leanZ = new OneEuroFilter(0.6f, 0.5f);
        readonly OneEuroFilter _eyeL = new OneEuroFilter(6f, 2f);
        readonly OneEuroFilter _eyeR = new OneEuroFilter(6f, 2f);
        readonly OneEuroFilter _brow = new OneEuroFilter(1.2f, 0.5f);
        readonly OneEuroFilter _mouth = new OneEuroFilter(5f, 1.5f);
        readonly OneEuroFilter _wide = new OneEuroFilter(2f, 0.5f);
        readonly OneEuroFilter _gazeX = new OneEuroFilter(1.0f, 0.3f);
        readonly OneEuroFilter _gazeY = new OneEuroFilter(0.8f, 0.3f);

        float _eyeOpenRefL = -1f, _eyeOpenRefR = -1f;
        float _browRef = float.NaN;
        float _mouthClosedRef = float.NaN;
        float _mouthWidthRef = float.NaN;

        double _lastTime = -1;
        float _trackingWeight;
        int _outliers;
        bool _hasValue;

        float _calibrationRemaining;
        int _calibrationSamples;
        Calibration _calibrationAccum;
        System.Action<Calibration> _calibrationDone;

        AvatarPose _pose;
        float _blinkL, _blinkR;
        float _autoBlinkTimer = 3f, _autoBlinkPhase = -1f;

        public void StartCalibration(System.Action<Calibration> done)
        {
            _calibrationRemaining = 1.2f;
            _calibrationSamples = 0;
            _calibrationAccum = new Calibration();
            _calibrationDone = done;
        }

        public void ResetAdaptation(Calibration c)
        {
            _eyeOpenRefL = c.eyeLeft;
            _eyeOpenRefR = c.eyeRight;
            _browRef = (c.browLeft + c.browRight) * 0.5f;
            _mouthClosedRef = c.mouthOpen;
            _mouthWidthRef = c.mouthWidth;
        }

        public void Observe(in FaceObservation o, AppSettings s, float frameDt)
        {
            LastObservation = o;
            if (!o.Found || o.Confidence < 0.3f)
                return;

            var c = s.calibration;
            if (_eyeOpenRefL < 0f) ResetAdaptation(c);

            float dt = _lastTime < 0 ? 1f / 30f : Mathf.Clamp((float)(o.Time - _lastTime), 1f / 120f, 0.25f);
            bool fresh = LostSeconds > LostDelay;

            float yaw = Mathf.DeltaAngle(c.yaw, o.Yaw);
            float pitch = Mathf.DeltaAngle(c.pitch, o.Pitch);
            float roll = Mathf.DeltaAngle(c.roll, o.Roll);
            if (Mathf.Abs(roll) > MaxReliableRoll || Mathf.Abs(yaw) > MaxReliableYaw)
                return;

            if (_hasValue && !fresh)
            {
                float jump = Mathf.Max(Mathf.Abs(yaw - _yaw.Value), Mathf.Abs(pitch - _pitch.Value), Mathf.Abs(roll - _roll.Value));
                if (jump > 35f * Mathf.Max(1f, dt * 30f) && _outliers < 3)
                {
                    _outliers++;
                    return;
                }
            }
            _outliers = 0;
            _lastTime = o.Time;
            LostSeconds = 0f;

            if (_calibrationRemaining > 0f) Accumulate(o);

            ConfigureFilters(s);
            float q = TrackingTuning.QualityWeighting ? Mathf.Clamp(o.Quality, 0.25f, 1f) : 1f;

            if (fresh || !_hasValue)
            {
                _yaw.Reset(yaw);
                _pitch.Reset(pitch);
                _roll.Reset(roll);
            }
            _yaw.Filter(yaw, dt, q);
            _pitch.Filter(pitch, dt, q);
            _roll.Filter(roll, dt, q);

            float leanX = (o.FaceCenter.x - c.faceX) / Mathf.Max(0.02f, c.faceScale) * 0.12f;
            float leanZ = (o.FaceScale / Mathf.Max(0.01f, c.faceScale) - 1f);
            _leanX.Filter(Mathf.Clamp(leanX, -1.5f, 1.5f), dt, q);
            _leanZ.Filter(Mathf.Clamp(leanZ, -0.5f, 0.5f), dt, q);

            float eyeComp = EyePoseCompensation(_pitch.Value, _yaw.Value);
            float eyeL = o.EyeLeft * eyeComp, eyeR = o.EyeRight * eyeComp;
            RawEyeLeft = eyeL;
            RawEyeRight = eyeR;
            AdaptOpenReference(ref _eyeOpenRefL, eyeL, dt);
            AdaptOpenReference(ref _eyeOpenRefR, eyeR, dt);
            _eyeL.Filter(Openness(eyeL, _eyeOpenRefL, s), dt);
            _eyeR.Filter(Openness(eyeR, _eyeOpenRefR, s), dt);

            float brow = (o.BrowLeft + o.BrowRight) * 0.5f + _pitch.Value * 0.00175f - Mathf.Abs(_yaw.Value) * 0.0021f;
            if (float.IsNaN(_browRef)) _browRef = brow;
            _browRef = Mathf.Lerp(_browRef, brow, dt * 0.01f);
            float browDelta = (brow - _browRef) / 0.07f;
            _brow.Filter(Mathf.Sign(browDelta) * Mathf.Max(0f, Mathf.Abs(browDelta) - 0.25f) / 0.75f, dt, q);

            if (float.IsNaN(_mouthClosedRef)) _mouthClosedRef = o.MouthOpen;
            if (o.MouthOpen < _mouthClosedRef) _mouthClosedRef = Mathf.Lerp(_mouthClosedRef, o.MouthOpen, dt * 0.5f);
            else _mouthClosedRef = Mathf.Lerp(_mouthClosedRef, o.MouthOpen, dt * 0.004f);
            float open = Mathf.Clamp01((o.MouthOpen - _mouthClosedRef - 0.004f) / 0.085f * s.mouthGain);
            _mouth.Filter(open, dt, q);
            if (float.IsNaN(_mouthWidthRef)) _mouthWidthRef = o.MouthWidth;
            _mouthWidthRef = Mathf.Lerp(_mouthWidthRef, o.MouthWidth, dt * 0.01f);
            _wide.Filter(Mathf.Clamp((o.MouthWidth / Mathf.Max(0.1f, _mouthWidthRef) - 1f) / 0.12f, -1f, 1f), dt, q);

            float eyesOpen = Mathf.Min(_eyeL.Value, _eyeR.Value);
            if (eyesOpen > 0.6f)
            {
                _gazeX.Filter(o.GazeX - c.gazeX, dt, q);
                _gazeY.Filter(o.GazeY - c.gazeY, dt, q);
            }
            _hasValue = true;
        }

        void ConfigureFilters(AppSettings s)
        {
            float h = Mathf.Clamp01(s.headSmoothing);
            float minCut = Mathf.Lerp(4f, 0.5f, h);
            float beta = Mathf.Lerp(0.06f, 0.008f, h);
            _yaw.MinCutoff = _pitch.MinCutoff = _roll.MinCutoff = minCut;
            _yaw.Beta = _pitch.Beta = _roll.Beta = beta;

            float f = Mathf.Clamp01(s.faceSmoothing);
            _mouth.MinCutoff = Mathf.Lerp(9f, 2.5f, f);
            _eyeL.MinCutoff = _eyeR.MinCutoff = Mathf.Lerp(10f, 3.5f, f);
            _brow.MinCutoff = Mathf.Lerp(2.5f, 0.6f, f);
            _gazeX.MinCutoff = _gazeY.MinCutoff = Mathf.Lerp(2f, 0.5f, f);
        }

        // While the eyes stay on the camera, tilting the head down turns the eyes up inside the head and the lids open wider
        // (about +1.5% per degree in the test recordings); tilting it up makes them look narrower (about -0.5% per degree).
        // Pitch is relative to the calibrated front, so a camera below the face (looking down into it) is already neutral.
        static float EyePoseCompensation(float pitch, float yaw)
        {
            if (!TrackingTuning.EyePitchModel)
                return 1f + Mathf.Max(0f, pitch) * 0.008f + Mathf.Abs(yaw) * Mathf.Deg2Rad * 0.15f;
            float apparent = 1f + 0.015f * Mathf.Clamp(pitch, 0f, 25f) + 0.005f * Mathf.Clamp(pitch, -30f, 0f);
            return (1f + Mathf.Abs(yaw) * Mathf.Deg2Rad * 0.05f) / apparent;
        }

        // Tracks roughly the 85th percentile so that blinks do not drag the reference down.
        static void AdaptOpenReference(ref float reference, float value, float dt)
        {
            const float quantile = 0.85f;
            float rate = reference * 0.35f * dt;
            reference += value > reference ? rate * quantile : -rate * (1f - quantile);
            reference = Mathf.Clamp(reference, 0.06f, 0.45f);
        }

        static float Openness(float value, float reference, AppSettings s)
        {
            // The left end reaches further than before (0.22 instead of 0.28) for eyes that close too easily; the default (0.4) is unchanged.
            float ease = Mathf.Clamp01(s.eyeCloseEase);
            float closeAt = ease < 0.4f ? Mathf.Lerp(0.22f, 0.44f, ease / 0.4f) : Mathf.Lerp(0.44f, 0.68f, (ease - 0.4f) / 0.6f);
            float openAt = closeAt + 0.22f;
            return Mathf.Clamp01((value / reference - closeAt) / (openAt - closeAt));
        }

        void Accumulate(in FaceObservation o)
        {
            var a = _calibrationAccum;
            a.yaw += o.Yaw; a.pitch += o.Pitch; a.roll += o.Roll;
            a.eyeLeft += o.EyeLeft; a.eyeRight += o.EyeRight;
            a.browLeft += o.BrowLeft; a.browRight += o.BrowRight;
            a.mouthOpen += o.MouthOpen; a.mouthWidth += o.MouthWidth;
            a.gazeX += o.GazeX; a.gazeY += o.GazeY;
            a.faceX += o.FaceCenter.x; a.faceY += o.FaceCenter.y; a.faceScale += o.FaceScale;
            _calibrationSamples++;
        }

        void FinishCalibration()
        {
            var a = _calibrationAccum;
            float n = _calibrationSamples;
            if (n < 5)
            {
                _calibrationDone?.Invoke(null);
                _calibrationDone = null;
                return;
            }
            a.yaw /= n; a.pitch /= n; a.roll /= n;
            a.eyeLeft = Mathf.Max(0.08f, a.eyeLeft / n); a.eyeRight = Mathf.Max(0.08f, a.eyeRight / n);
            a.browLeft /= n; a.browRight /= n;
            a.mouthOpen /= n; a.mouthWidth /= n;
            a.gazeX /= n; a.gazeY /= n;
            a.faceX /= n; a.faceY /= n; a.faceScale /= n;
            a.valid = true;
            _calibrationAccum = a;
            ResetAdaptation(a);
            _yaw.Reset(0f); _pitch.Reset(0f); _roll.Reset(0f);
            _gazeX.Reset(0f); _gazeY.Reset(0f);
            _calibrationDone?.Invoke(a);
            _calibrationDone = null;
        }

        public AvatarPose Update(AppSettings s, float dt, float time)
        {
            LostSeconds += dt;
            if (_calibrationRemaining > 0f)
            {
                _calibrationRemaining -= dt;
                if (_calibrationRemaining <= 0f) FinishCalibration();
            }

            float targetWeight = _hasValue && LostSeconds < LostDelay ? 1f : 0f;
            float rate = targetWeight > _trackingWeight ? dt / 0.25f : dt / ReturnSeconds;
            _trackingWeight = Mathf.MoveTowards(_trackingWeight, targetWeight, rate);
            float w = Smooth(_trackingWeight);

            float mirror = s.mirror ? 1f : -1f;
            float yaw = SoftClamp(_yaw.Value * s.headYawGain, 60f);
            float pitch = SoftClamp(_pitch.Value * s.headPitchGain, 35f);
            float roll = SoftClamp(_roll.Value * s.headRollGain, 30f);

            var target = new AvatarPose
            {
                HeadYaw = yaw * mirror * w,
                HeadPitch = pitch * w,
                HeadRoll = roll * mirror * w,
                LeanRoll = -_leanX.Value * mirror * 6f * s.bodyLean * w,
                LeanPitch = _leanZ.Value * 10f * s.bodyLean * w,
                BrowUp = Mathf.Clamp(_brow.Value * s.browGain, -1f, 1f) * w,
                LookYaw = Mathf.Clamp(_gazeX.Value * 28f * s.gazeGain, -25f, 25f) * mirror * w * (s.gazeEnabled ? 1f : 0f),
                LookPitch = Mathf.Clamp(_gazeY.Value * 30f * s.gazeGain, -15f, 15f) * w * (s.gazeEnabled ? 1f : 0f),
                TrackingWeight = w,
            };

            float openL = _eyeL.Initialized ? _eyeL.Value : 1f;
            float openR = _eyeR.Initialized ? _eyeR.Value : 1f;
            if (s.linkEyes)
            {
                float diff = openL - openR;
                float avg = (openL + openR) * 0.5f;
                bool wink = Mathf.Abs(diff) > 0.55f && Mathf.Min(openL, openR) < 0.2f;
                if (!wink) openL = openR = avg;
            }
            float trackedBlinkImgL = Shape(1f - openL);
            float trackedBlinkImgR = Shape(1f - openR);
            float auto = AutoBlink(s, dt);
            float blinkImgL = Mathf.Lerp(auto, trackedBlinkImgL, w);
            float blinkImgR = Mathf.Lerp(auto, trackedBlinkImgR, w);
            _blinkL = blinkImgL;
            _blinkR = blinkImgR;
            // Image-left eye is the user's right eye. Mirror mode maps it to the avatar's left eye on screen-left.
            target.BlinkLeft = s.mirror ? _blinkL : _blinkR;
            target.BlinkRight = s.mirror ? _blinkR : _blinkL;
            target.LookYaw *= 1f - Mathf.Max(target.BlinkLeft, target.BlinkRight);

            float mouthOpen = _mouth.Initialized ? _mouth.Value * w : 0f;
            float wide = _wide.Initialized ? _wide.Value * w : 0f;
            CameraMouthOpen = mouthOpen;
            CameraMouthWide = wide;

            SmoothTowards(ref _pose.HeadYaw, ref _velocity[0], target.HeadYaw, dt);
            SmoothTowards(ref _pose.HeadPitch, ref _velocity[1], target.HeadPitch, dt);
            SmoothTowards(ref _pose.HeadRoll, ref _velocity[2], target.HeadRoll, dt);
            SmoothTowards(ref _pose.LeanRoll, ref _velocity[3], target.LeanRoll, dt);
            SmoothTowards(ref _pose.LeanPitch, ref _velocity[4], target.LeanPitch, dt);
            SmoothTowards(ref _pose.LookYaw, ref _velocity[5], target.LookYaw, dt);
            SmoothTowards(ref _pose.LookPitch, ref _velocity[6], target.LookPitch, dt);
            SmoothTowards(ref _pose.BrowUp, ref _velocity[7], target.BrowUp, dt);
            _pose.BlinkLeft = target.BlinkLeft;
            _pose.BlinkRight = target.BlinkRight;
            _pose.TrackingWeight = target.TrackingWeight;
            return _pose;
        }

        readonly float[] _velocity = new float[8];

        static void SmoothTowards(ref float value, ref float velocity, float target, float dt)
        {
            if (dt <= 0f) return;
            value = Mathf.SmoothDamp(value, target, ref velocity, OutputSmoothTime, Mathf.Infinity, dt);
        }

        // Linear near zero, eases into the limit instead of hitting it.
        static float SoftClamp(float x, float limit)
        {
            float knee = limit * 0.7f;
            float a = Mathf.Abs(x);
            if (a <= knee) return x;
            float over = (a - knee) / (limit - knee);
            return Mathf.Sign(x) * (knee + (limit - knee) * (1f - Mathf.Exp(-over)));
        }

        static float Shape(float blink)
        {
            if (blink > 0.82f) return 1f;
            return Mathf.SmoothStep(0f, 1f, blink / 0.82f);
        }

        float AutoBlink(AppSettings s, float dt)
        {
            if (!s.autoBlinkWhenLost) return 0f;
            if (_autoBlinkPhase >= 0f)
            {
                _autoBlinkPhase += dt / 0.16f;
                if (_autoBlinkPhase >= 1f)
                {
                    _autoBlinkPhase = -1f;
                    _autoBlinkTimer = Random.Range(2.5f, 6f);
                    return 0f;
                }
                return Mathf.Sin(_autoBlinkPhase * Mathf.PI);
            }
            _autoBlinkTimer -= dt;
            if (_autoBlinkTimer <= 0f) _autoBlinkPhase = 0f;
            return 0f;
        }

        static float Smooth(float x) => x * x * (3f - 2f * x);
    }
}
