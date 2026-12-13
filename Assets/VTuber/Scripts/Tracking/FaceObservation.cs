using UnityEngine;

namespace VTuber.Tracking
{
    // Image-space measurements of one camera frame. "Left"/"Right" are image sides, before any mirroring.
    public struct FaceObservation
    {
        public bool Found;
        public double Time;
        public float Confidence;
        public float ProcessMs;

        public float Yaw;
        public float Pitch;
        public float Roll;

        public float EyeLeft;
        public float EyeRight;
        public float BrowLeft;
        public float BrowRight;
        public float MouthOpen;
        public float MouthWidth;
        public float GazeX;
        public float GazeY;

        public Vector2 FaceCenter;
        public float FaceScale;

        public static bool Extract(float[] o, int width, int height, ref FaceObservation f)
        {
            f.Found = false;
            f.ProcessMs = o[9];
            if (o[0] < 0.5f) return false;
            f.Confidence = o[4];

            int eyeA = Count(o, FaceRegion.EyeA), eyeB = Count(o, FaceRegion.EyeB);
            int inner = Count(o, FaceRegion.InnerLips), outer = Count(o, FaceRegion.OuterLips);
            int nose = Count(o, FaceRegion.Nose), contour = Count(o, FaceRegion.Contour);
            if (eyeA < 4 || eyeB < 4 || inner < 4 || outer < 4 || nose < 3 || contour < 5) return false;

            Vector2 ca = Centroid(o, FaceRegion.EyeA), cb = Centroid(o, FaceRegion.EyeB);
            bool swap = ca.x > cb.x;
            FaceRegion leftEye = swap ? FaceRegion.EyeB : FaceRegion.EyeA;
            FaceRegion rightEye = swap ? FaceRegion.EyeA : FaceRegion.EyeB;
            FaceRegion leftBrow = swap ? FaceRegion.BrowB : FaceRegion.BrowA;
            FaceRegion rightBrow = swap ? FaceRegion.BrowA : FaceRegion.BrowB;
            FaceRegion leftPupil = swap ? FaceRegion.PupilB : FaceRegion.PupilA;
            FaceRegion rightPupil = swap ? FaceRegion.PupilA : FaceRegion.PupilB;
            Vector2 el = swap ? cb : ca, er = swap ? ca : cb;

            Vector2 mid = (el + er) * 0.5f;
            float iod = Vector2.Distance(el, er);
            if (iod < 4f) return false;
            float angle = Mathf.Atan2(er.y - el.y, er.x - el.x);
            var frame = new LocalFrame(mid, angle, iod);

            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < contour; i++)
            {
                float x = frame.Map(Point(o, FaceRegion.Contour, i)).x;
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
            }
            float halfWidth = (maxX - minX) * 0.5f;
            if (halfWidth < 0.2f) return false;

            Vector2 noseTip = new Vector2(0f, float.MaxValue);
            for (int i = 0; i < nose; i++)
            {
                var p = frame.Map(Point(o, FaceRegion.Nose, i));
                if (p.y < noseTip.y) noseTip = p;
            }
            float yawRatio = Mathf.Clamp((noseTip.x - (minX + maxX) * 0.5f) / halfWidth, -0.95f, 0.95f);
            float landmarkYaw = Mathf.Asin(yawRatio) * Mathf.Rad2Deg;
            float landmarkPitch = (-noseTip.y - 0.72f) / 0.35f * Mathf.Rad2Deg;

            f.Yaw = Mathf.Lerp(o[1] * Mathf.Rad2Deg, landmarkYaw, 0.7f);
            f.Pitch = Mathf.Lerp(o[2] * Mathf.Rad2Deg, landmarkPitch, 0.5f);
            f.Roll = angle * Mathf.Rad2Deg;

            f.EyeLeft = EyeOpenness(o, leftEye, frame);
            f.EyeRight = EyeOpenness(o, rightEye, frame);
            f.BrowLeft = frame.Map(Centroid(o, leftBrow)).y;
            f.BrowRight = frame.Map(Centroid(o, rightBrow)).y;

            f.MouthOpen = Mathf.Abs(Area(o, FaceRegion.InnerLips, frame));
            float lipMin = float.MaxValue, lipMax = float.MinValue;
            for (int i = 0; i < outer; i++)
            {
                float x = frame.Map(Point(o, FaceRegion.OuterLips, i)).x;
                lipMin = Mathf.Min(lipMin, x);
                lipMax = Mathf.Max(lipMax, x);
            }
            f.MouthWidth = (lipMax - lipMin) / Mathf.Max(0.3f, Mathf.Cos(landmarkYaw * Mathf.Deg2Rad));

            f.GazeX = 0f;
            f.GazeY = 0f;
            int gazeSamples = 0;
            AccumulateGaze(o, leftEye, leftPupil, frame, ref f.GazeX, ref f.GazeY, ref gazeSamples);
            AccumulateGaze(o, rightEye, rightPupil, frame, ref f.GazeX, ref f.GazeY, ref gazeSamples);
            if (gazeSamples > 0)
            {
                f.GazeX /= gazeSamples;
                f.GazeY /= gazeSamples;
            }

            f.FaceCenter = new Vector2(mid.x / width, mid.y / height);
            f.FaceScale = iod / width;
            f.Found = true;
            return true;
        }

        struct LocalFrame
        {
            readonly Vector2 _origin;
            readonly float _cos, _sin, _invScale;

            public LocalFrame(Vector2 origin, float angle, float scale)
            {
                _origin = origin;
                _cos = Mathf.Cos(-angle);
                _sin = Mathf.Sin(-angle);
                _invScale = 1f / scale;
            }

            public Vector2 Map(Vector2 p)
            {
                float x = p.x - _origin.x, y = p.y - _origin.y;
                return new Vector2((x * _cos - y * _sin) * _invScale, (x * _sin + y * _cos) * _invScale);
            }
        }

        static int Count(float[] o, FaceRegion r) => (int)o[NativeFace.HeaderSize + (int)r * NativeFace.RegionStride];

        static Vector2 Point(float[] o, FaceRegion r, int i)
        {
            int b = NativeFace.HeaderSize + (int)r * NativeFace.RegionStride + 1 + i * 2;
            return new Vector2(o[b], o[b + 1]);
        }

        static Vector2 Centroid(float[] o, FaceRegion r)
        {
            int n = Count(o, r);
            if (n == 0) return Vector2.zero;
            Vector2 s = Vector2.zero;
            for (int i = 0; i < n; i++) s += Point(o, r, i);
            return s / n;
        }

        static float Area(float[] o, FaceRegion r, LocalFrame frame)
        {
            int n = Count(o, r);
            float a = 0f;
            for (int i = 0; i < n; i++)
            {
                var p = frame.Map(Point(o, r, i));
                var q = frame.Map(Point(o, r, (i + 1) % n));
                a += p.x * q.y - q.x * p.y;
            }
            return a * 0.5f;
        }

        static float EyeOpenness(float[] o, FaceRegion eye, LocalFrame frame)
        {
            int n = Count(o, eye);
            float minX = float.MaxValue, maxX = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float x = frame.Map(Point(o, eye, i)).x;
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
            }
            float w = maxX - minX;
            if (w < 1e-4f) return 0f;
            return Mathf.Abs(Area(o, eye, frame)) / (w * w);
        }

        static void AccumulateGaze(float[] o, FaceRegion eye, FaceRegion pupil, LocalFrame frame, ref float gx, ref float gy, ref int samples)
        {
            int n = Count(o, eye);
            if (n < 4 || Count(o, pupil) < 1) return;
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                var p = frame.Map(Point(o, eye, i));
                minX = Mathf.Min(minX, p.x); maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y);
            }
            float halfW = (maxX - minX) * 0.5f;
            if (halfW < 1e-4f) return;
            var c = frame.Map(Point(o, pupil, 0));
            gx += (c.x - (minX + maxX) * 0.5f) / halfW;
            gy += (c.y - (minY + maxY) * 0.5f) / halfW;
            samples++;
        }
    }
}
