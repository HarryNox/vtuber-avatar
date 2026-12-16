namespace VTuber.Tracking
{
    // Switches for the robustness measures, so that the verification mode can compare them with the previous behaviour.
    public static class TrackingTuning
    {
        // Brighten dark frames and smooth noisy ones before Vision (native plugin).
        public static bool Enhance = true;
        // Give Vision a wider picture when the face is small (far from the camera).
        public static bool AdaptiveResolution = true;
        // Trust the detector's head angles instead of the landmarks when the face is partly out of the picture.
        public static bool BorderAware = true;
        // Move the filters less on frames that Vision reports as imprecise.
        public static bool QualityWeighting = true;

        // Eye openness corrected for head pitch as measured (head down = wider-looking eyes), instead of the old guess.
        public static bool EyePitchModel = true;

        // Use the (slow) 3D body pose as a depth hint for the elbows and wrists and for the torso twist.
        public static bool BodyDepth3D = true;
        // Push the hands and elbows out of the torso and head.
        public static bool BodyCollision = true;

        public static void ApplyNative()
        {
            NativeFace.VT_SetOption((int)FaceOption.Enhance, Enhance ? 1f : 0f);
            NativeFace.VT_SetOption((int)FaceOption.DenoiseFrom, Enhance ? 2.8f : 0f);
        }
    }
}
