using UnityEngine;

namespace VTuber.Tracking
{
    // A rotated rectangle in the camera picture: pixels with y down, angle clockwise in radians.
    public struct Region
    {
        public Vector2 Center;
        public float Width, Height;
        public float Angle;

        public Region(Vector2 center, float width, float height, float angle)
        {
            Center = center;
            Width = width;
            Height = height;
            Angle = angle;
        }

        // The smallest upright square that holds the whole picture.
        public static Region Whole(int width, int height)
        {
            float side = Mathf.Max(width, height);
            return new Region(new Vector2(width * 0.5f, height * 0.5f), side, side, 0f);
        }

        // u, v from 0 to 1 across the region.
        public Vector2 Map(float u, float v)
        {
            float cos = Mathf.Cos(Angle), sin = Mathf.Sin(Angle);
            float x = (u - 0.5f) * Width, y = (v - 0.5f) * Height;
            return new Vector2(Center.x + x * cos - y * sin, Center.y + x * sin + y * cos);
        }

        // Moves the region along its own axes (fractions of its size) and makes it a square of the longer side x scale.
        public Region ShiftedSquare(float scale, float shiftY)
        {
            float dy = Height * shiftY;
            var center = new Vector2(Center.x - dy * Mathf.Sin(Angle), Center.y + dy * Mathf.Cos(Angle));
            float side = Mathf.Max(Width, Height) * scale;
            return new Region(center, side, side, Angle);
        }

        // The clockwise angle that turns the direction from a to b to the wanted one (0 = right, 90 = up).
        public static float AngleTo(Vector2 a, Vector2 b, float wantedDegrees)
        {
            float angle = wantedDegrees * Mathf.Deg2Rad - Mathf.Atan2(-(b.y - a.y), b.x - a.x);
            return angle - 2f * Mathf.PI * Mathf.Floor((angle + Mathf.PI) / (2f * Mathf.PI));
        }

        // Shared area of the two upright bounding squares, as a fraction of the smaller one.
        public static float Overlap(in Region a, in Region b)
        {
            float x = Mathf.Min(a.Center.x + a.Width * 0.5f, b.Center.x + b.Width * 0.5f) - Mathf.Max(a.Center.x - a.Width * 0.5f, b.Center.x - b.Width * 0.5f);
            float y = Mathf.Min(a.Center.y + a.Height * 0.5f, b.Center.y + b.Height * 0.5f) - Mathf.Max(a.Center.y - a.Height * 0.5f, b.Center.y - b.Height * 0.5f);
            if (x <= 0f || y <= 0f) return 0f;
            return x * y / Mathf.Max(1f, Mathf.Min(a.Width * a.Height, b.Width * b.Height));
        }
    }
}
