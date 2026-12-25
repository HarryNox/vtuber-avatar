namespace VTuber.Tracking
{
    // Layout of the per-frame landmark buffer that every tracking backend fills: a header, then for each region a point
    // count and up to MaxPoints (x, y) pairs in pixels with y up. The preview, the statistics and FaceObservation read it.
    public static class FaceLayout
    {
        public const int HeaderSize = 17;
        public const int RegionCount = 12;
        public const int MaxPoints = 40;
        public const int RegionStride = 1 + MaxPoints * 2;
        public const int BufferSize = HeaderSize + RegionCount * RegionStride;
    }

    // Indices of the per-frame values in front of the landmarks (see Native/VTFaceTracker.m).
    public static class FaceHeader
    {
        public const int Found = 0, Yaw = 1, Pitch = 2, Roll = 3, LandmarkConfidence = 4, BoxX = 5, BoxY = 6, BoxW = 7, BoxH = 8, ProcessMs = 9;
        public const int Precision = 10, DetectorConfidence = 11, Brightness = 12, Gain = 13, Noise = 14, Smoothed = 15, BorderMargin = 16;
    }

    public enum FaceRegion
    {
        Contour, EyeA, EyeB, BrowA, BrowB, Nose, NoseCrest, MedianLine, OuterLips, InnerLips, PupilA, PupilB
    }
}
