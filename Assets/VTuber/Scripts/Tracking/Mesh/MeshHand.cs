using UnityEngine;

namespace VTuber.Tracking
{
    // One followed hand of MediaPipe's hand models.
    public sealed class MeshHand
    {
        // Layout of the joined output.
        const int PresenceAt = HandPoint.Count * 3, SideAt = PresenceAt + 1;
        public const float MinPresence = 0.5f;
        // The rigid part of the hand (wrist, thumb base and knuckles), which decides where to look next.
        static readonly int[] Palm = { 0, 1, 2, 3, 5, 6, 9, 10, 13, 14, 17, 18 };

        public bool Active;
        public Region Region;
        public float Presence;
        // Smoothed: above 0.5 when the hand looks like a right hand.
        public float RightScore;
        public readonly Vector2[] Points = new Vector2[HandPoint.Count];   // pixels, y down

        public static MeshModel CreateModel() => new MeshModel("hand_landmarks", 224,
            outputs => new[] { MeshModel.Join(outputs[0], outputs[1], outputs[2]) }, signedInput: false, zeroOutside: false);
        public static MeshModel CreateDetectorModel() => new MeshModel("palm_detector", 192, MeshModel.Join2, signedInput: false, zeroOutside: true);
        public static AnchorDetector CreateDetector() => new AnchorDetector(192, 0.5f, 7, 8, 16, 16, 16);

        // Points 0 and 2 of the palm detector are the wrist and the middle knuckle.
        public static Region RegionOf(in Detection d, in Region source)
        {
            Vector2 wrist = source.Map(d.Points[0].x, d.Points[0].y), middle = source.Map(d.Points[2].x, d.Points[2].y);
            return new Region(source.Map(d.X, d.Y), d.Width * source.Width, d.Height * source.Height, Region.AngleTo(wrist, middle, 90f)).ShiftedSquare(2.6f, -0.5f);
        }

        public void Begin(in Region region)
        {
            Active = true;
            Region = region;
            RightScore = -1f;
        }

        public void Read(float[] raw, in Region region, int size)
        {
            Presence = raw[PresenceAt];
            if (!(Presence >= MinPresence))
            {
                Active = false;
                return;
            }
            float right = raw[SideAt];
            RightScore = RightScore < 0f ? right : Mathf.Lerp(RightScore, right, 0.2f);
            for (int i = 0; i < Points.Length; i++) Points[i] = region.Map(raw[i * 3] / size, raw[i * 3 + 1] / size);
            Region = Follow();
        }

        Region Follow()
        {
            var knuckles = ((Points[HandPoint.IndexMcp] + Points[HandPoint.RingMcp]) * 0.5f + Points[HandPoint.MiddleMcp]) * 0.5f;
            float angle = Region.AngleTo(Points[HandPoint.Wrist], knuckles, 90f);
            float cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
            float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            foreach (int i in Palm)
            {
                var p = Points[i];
                float x = p.x * cos + p.y * sin, y = -p.x * sin + p.y * cos;
                x0 = Mathf.Min(x0, x);
                x1 = Mathf.Max(x1, x);
                y0 = Mathf.Min(y0, y);
                y1 = Mathf.Max(y1, y);
            }
            float cx = (x0 + x1) * 0.5f, cy = (y0 + y1) * 0.5f;
            return new Region(new Vector2(cx * cos - cy * sin, cx * sin + cy * cos), x1 - x0, y1 - y0, angle).ShiftedSquare(2f, -0.1f);
        }

        public void Observe(HandObservation o, int pictureHeight)
        {
            o.Valid = Active;
            if (!Active) return;
            o.Chirality = RightScore > 0.5f ? 1 : -1;
            o.Confidence = Presence;
            for (int i = 0; i < Points.Length; i++) o.Points[i] = new Vector3(Points[i].x, pictureHeight - Points[i].y, Presence);
        }
    }
}
