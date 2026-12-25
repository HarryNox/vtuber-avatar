using Unity.InferenceEngine;
using UnityEngine;

namespace VTuber.Tracking
{
    // MediaPipe's face models: the 478 point mesh with the blend shape scores computed from it, and how both become a
    // FaceObservation on the scales that FaceSolver was tuned for.
    public static class MeshFace
    {
        public const int PointCount = 478;
        const int BlendCount = 52;
        // Layout of the joined output.
        const int PresenceAt = PointCount * 3, BlendAt = PresenceAt + 1;
        public const float MinPresence = 0.5f;
        // Blink scores of the eyes at the left (points around 33) and the right of the picture.
        const int BlinkA = 10, BlinkB = 9;
        // The mesh opens the inner lips wider than Apple Vision does.
        const float MouthScale = 0.62f;

        // Rings and lines of the mesh in the order of FaceRegion ("A" is the person's right side: left in the picture).
        static readonly int[][] Regions =
        {
            new[] { 454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58, 132, 93, 234 },
            new[] { 33, 7, 163, 144, 145, 153, 154, 155, 133, 173, 157, 158, 159, 160, 161, 246 },
            new[] { 263, 249, 390, 373, 374, 380, 381, 382, 362, 398, 384, 385, 386, 387, 388, 466 },
            new[] { 70, 63, 105, 66, 107, 55, 65, 52, 53, 46 },
            new[] { 300, 293, 334, 296, 336, 285, 295, 282, 283, 276 },
            new[] { 129, 98, 97, 2, 326, 327, 358 },
            new[] { 168, 6, 197, 195, 5, 4 },
            new[] { 10, 151, 9, 8, 168, 6, 197, 195, 5, 4, 1, 2, 164, 0, 17, 18, 200, 199, 175, 152 },
            new[] { 61, 146, 91, 181, 84, 17, 314, 405, 321, 375, 291, 409, 270, 269, 267, 0, 37, 39, 40, 185 },
            new[] { 78, 95, 88, 178, 87, 14, 317, 402, 318, 324, 308, 415, 310, 311, 312, 13, 82, 81, 80, 191 },
            new[] { 468 },
            new[] { 473 },
        };

        // The points that the blend shape model takes, from MediaPipe's face_blendshapes_graph.cc.
        static readonly int[] BlendPoints =
        {
            0, 1, 4, 5, 6, 7, 8, 10, 13, 14, 17, 21, 33, 37, 39, 40, 46, 52, 53, 54, 55, 58, 61, 63, 65, 66, 67, 70, 78, 80,
            81, 82, 84, 87, 88, 91, 93, 95, 103, 105, 107, 109, 127, 132, 133, 136, 144, 145, 146, 148, 149, 150, 152, 153,
            154, 155, 157, 158, 159, 160, 161, 162, 163, 168, 172, 173, 176, 178, 181, 185, 191, 195, 197, 234, 246, 249,
            251, 263, 267, 269, 270, 276, 282, 283, 284, 285, 288, 291, 293, 295, 296, 297, 300, 308, 310, 311, 312, 314,
            317, 318, 321, 323, 324, 332, 334, 336, 338, 356, 361, 362, 365, 373, 374, 375, 377, 378, 379, 380, 381, 382,
            384, 385, 386, 387, 388, 389, 390, 397, 398, 400, 402, 405, 409, 415, 454, 466, 468, 469, 470, 471, 472, 473,
            474, 475, 476, 477,
        };

        public static MeshModel CreateModel() => new MeshModel("face_landmarks", 256, outputs =>
        {
            var points = outputs[0].Reshape(new[] { PointCount, 3 });
            var blend = MeshModel.LoadModel("face_blendshapes");
            var chosen = points.IndexSelect(0, Functional.Constant(BlendPoints)).Narrow(1, 0, 2).Reshape(new[] { 1, BlendPoints.Length, 2 });
            return new[] { MeshModel.Join(points, outputs[1], Functional.Forward(blend, chosen)[0]) };
        }, signedInput: false, zeroOutside: false);

        // Faces cut off by the edge of the picture score low; the landmark model decides whether a weak find is a face.
        public const float ClearFind = 0.5f;
        const float WeakFind = 0.3f;
        public static AnchorDetector CreateDetector() => new AnchorDetector(128, WeakFind, 6, 8, 16, 16, 16);

        public static MeshModel CreateDetectorModel() => new MeshModel("face_detector", 128, MeshModel.Join2, signedInput: true, zeroOutside: true);

        // The part of the picture to look at for a detected face (points 0 and 1 are the eyes).
        public static Region RegionOf(in Detection d, in Region source)
        {
            Vector2 a = source.Map(d.Points[0].x, d.Points[0].y), b = source.Map(d.Points[1].x, d.Points[1].y);
            return new Region(source.Map(d.X, d.Y), d.Width * source.Width, d.Height * source.Height, Region.AngleTo(a, b, 0f)).ShiftedSquare(1.5f, 0f);
        }

        // Picture pixels, x right, y up, z towards the camera in the same scale.
        public static float Read(float[] raw, in Region region, int size, int pictureHeight, Vector3[] points)
        {
            float scale = region.Width / size;
            for (int i = 0; i < PointCount; i++)
            {
                var p = region.Map(raw[i * 3] / size, raw[i * 3 + 1] / size);
                points[i] = new Vector3(p.x, pictureHeight - p.y, -raw[i * 3 + 2] * scale);
            }
            return 1f / (1f + Mathf.Exp(-raw[PresenceAt]));
        }

        // Where the face will be looked for in the next picture.
        public static Region Follow(Vector3[] points, int pictureHeight)
        {
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            foreach (var p in points)
            {
                x0 = Mathf.Min(x0, p.x);
                x1 = Mathf.Max(x1, p.x);
                y0 = Mathf.Min(y0, p.y);
                y1 = Mathf.Max(y1, p.y);
            }
            float angle = Region.AngleTo(new Vector2(points[33].x, -points[33].y), new Vector2(points[263].x, -points[263].y), 0f);
            var center = new Vector2((x0 + x1) * 0.5f, pictureHeight - (y0 + y1) * 0.5f);
            return new Region(center, x1 - x0, y1 - y0, angle).ShiftedSquare(1.5f, 0f);
        }

        // Writes the FaceLayout buffer (preview and statistics) and the observation.
        public static void Observe(Vector3[] points, float[] raw, float presence, int width, int height, float[] buffer, EyeClosing eyeA, EyeClosing eyeB, ref FaceObservation o)
        {
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue, margin = float.MaxValue;
            for (int r = 0; r < Regions.Length; r++)
            {
                int b = FaceLayout.HeaderSize + r * FaceLayout.RegionStride;
                var ring = Regions[r];
                buffer[b] = ring.Length;
                for (int i = 0; i < ring.Length; i++)
                {
                    var p = points[ring[i]];
                    buffer[b + 1 + i * 2] = p.x;
                    buffer[b + 2 + i * 2] = p.y;
                    x0 = Mathf.Min(x0, p.x);
                    x1 = Mathf.Max(x1, p.x);
                    y0 = Mathf.Min(y0, p.y);
                    y1 = Mathf.Max(y1, p.y);
                    margin = Mathf.Min(margin, Mathf.Min(Mathf.Min(p.x, width - p.x), Mathf.Min(p.y, height - p.y)));
                }
            }
            var q = HeadPose.Fit(points);
            var forward = q * Vector3.forward;
            float yaw = Mathf.Atan2(forward.x, forward.z), pitch = -Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f));
            var level = Quaternion.AngleAxis(yaw * Mathf.Rad2Deg, Vector3.up) * Quaternion.AngleAxis(pitch * Mathf.Rad2Deg, Vector3.right);
            var right = Quaternion.Inverse(level) * (q * Vector3.right);
            float roll = Mathf.Atan2(right.y, right.x);

            buffer[FaceHeader.Found] = 1f;
            buffer[FaceHeader.Yaw] = yaw;
            buffer[FaceHeader.Pitch] = pitch;
            buffer[FaceHeader.Roll] = roll;
            buffer[FaceHeader.LandmarkConfidence] = buffer[FaceHeader.DetectorConfidence] = presence;
            buffer[FaceHeader.BoxX] = x0;
            buffer[FaceHeader.BoxY] = y0;
            buffer[FaceHeader.BoxW] = x1 - x0;
            buffer[FaceHeader.BoxH] = y1 - y0;
            buffer[FaceHeader.Precision] = 0f;
            buffer[FaceHeader.BorderMargin] = margin / Mathf.Max(1f, x1 - x0);
            if (!FaceObservation.Extract(buffer, width, height, ref o)) return;
            o.Yaw = yaw * Mathf.Rad2Deg;
            o.Pitch = pitch * Mathf.Rad2Deg;
            o.Roll = roll * Mathf.Rad2Deg;
            o.EyeLeft = eyeA.Deepen(Openness(o.EyeLeft, Blend(raw, BlinkA)), o.Time);
            o.EyeRight = eyeB.Deepen(Openness(o.EyeRight, Blend(raw, BlinkB)), o.Time);
            o.MouthOpen *= MouthScale;
        }

        // The shape of the lids and the blink score of the network: they fail on different pictures. The factors bring both to
        // the scale of Apple Vision's outlines, which the thresholds of FaceSolver are made for.
        static float Openness(float lids, float blink) => 0.6f * (0.55f * lids + 0.058f) + 0.08f * (1f - blink);

        static float Blend(float[] raw, int shape) => raw[BlendAt + shape];
    }

    // In a quick blink the mesh closes the eye only part of the way. What an eye lost against its widest opening of the last
    // moments counts more, so that quick closings become full ones while slow ones, as when looking down, stay as they are.
    public sealed class EyeClosing
    {
        const float Gain = 1.2f, HoldSeconds = 0.18f, Ignored = 0.22f;
        float _widest = float.NaN;
        double _time;

        public void Reset() => _widest = float.NaN;

        public float Deepen(float openness, double time)
        {
            float dt = Mathf.Clamp((float)(time - _time), 0f, HoldSeconds);
            _time = time;
            _widest = float.IsNaN(_widest) ? openness : Mathf.Max(openness, Mathf.Lerp(_widest, openness, dt / HoldSeconds));
            return Mathf.Max(0f, openness - Gain * Mathf.Max(0f, _widest * (1f - Ignored) - openness));
        }
    }
}
