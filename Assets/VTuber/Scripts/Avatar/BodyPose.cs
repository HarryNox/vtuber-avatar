using UnityEngine;

namespace VTuber.Avatar
{
    // Upper body targets from the body tracker, in avatar space: x = the avatar's right, y = up, z = forward (towards the
    // camera). Sides are the avatar's own (the mirror setting has already been applied).
    public sealed class BodyPose
    {
        // 0 = torso follows the head only (as before), 1 = torso from the tracked shoulders.
        public float TorsoWeight;
        public float Roll, Pitch, Yaw;          // degrees, AvatarPose conventions
        public float ShrugLeft, ShrugRight;     // shoulder lift in shoulder widths (positive = up)
        public readonly ArmPose Left = new ArmPose(), Right = new ArmPose();

        public ArmPose Arm(bool left) => left ? Left : Right;
    }

    public sealed class ArmPose
    {
        public float Weight;            // 0 = rest pose, 1 = tracked
        public float ElbowWeight;       // how much the elbow position comes from the camera (else it is inferred)
        // Image-plane offsets, normalised by the person's own segment lengths so that they map onto any avatar:
        // Elbow = shoulder -> elbow in upper arm lengths, Forearm = elbow -> wrist in forearm lengths,
        // Wrist = shoulder -> wrist in whole arm lengths (used when the elbow is not seen).
        public Vector2 Elbow, Forearm, Wrist;
        public float DepthWeight;       // weight of the 3D pose depth hint
        public float UpperDepth, ForeDepth; // z of the upper arm / forearm unit directions from the 3D pose

        public float HandWeight;        // 0 = rest hand, 1 = tracked palm orientation
        public Vector3 HandForward;     // wrist -> middle finger base, unit
        public Vector3 HandAcross;      // little finger base -> index finger base (towards the thumb), unit
        public float FingerWeight;
        public readonly float[] Curl = new float[15];   // per finger (thumb, index, middle, ring, little) x 3 segments, degrees
        public readonly float[] Spread = new float[5];  // degrees, positive towards the thumb side
    }
}
