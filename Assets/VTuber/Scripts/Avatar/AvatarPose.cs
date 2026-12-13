namespace VTuber.Avatar
{
    // Avatar-space targets. Angles in degrees: yaw + = avatar turns to its own right, pitch + = looks down,
    // roll + = tilts toward its own left shoulder. Look yaw + = right, look pitch + = up (UniVRM convention).
    public struct AvatarPose
    {
        public float HeadYaw, HeadPitch, HeadRoll;
        public float LeanRoll, LeanPitch;
        public float BlinkLeft, BlinkRight;
        public float BrowUp;
        public float LookYaw, LookPitch;
        public float Aa, Ih, Ou, Ee, Oh;
        public float TrackingWeight;
    }
}
