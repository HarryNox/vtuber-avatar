using UnityEngine;

namespace VTuber.Tracking
{
    // Joints of Vision's 2D body pose, in the order the native plugin writes them.
    public enum BodyJoint
    {
        Nose, LeftEye, RightEye, LeftEar, RightEar, Neck, LeftShoulder, RightShoulder, LeftElbow, RightElbow,
        LeftWrist, RightWrist, Root, LeftHip, RightHip, LeftKnee, RightKnee, LeftAnkle, RightAnkle,
    }

    // Points of Vision's hand pose. Fingers are 4 points each from the base (CMC/MCP) to the tip.
    public static class HandPoint
    {
        public const int Wrist = 0, ThumbCmc = 1, ThumbTip = 4, IndexMcp = 5, IndexTip = 8, MiddleMcp = 9, MiddleTip = 12,
            RingMcp = 13, RingTip = 16, LittleMcp = 17, LittleTip = 20, Count = 21;
        public static int Finger(int finger, int segment) => 1 + finger * 4 + segment;
    }

    // Joints of the 3D body pose, in the order the native plugin writes them.
    public enum Body3DJoint
    {
        TopHead, CenterHead, CenterShoulder, LeftShoulder, RightShoulder, LeftElbow, RightElbow, LeftWrist, RightWrist,
        Spine, Root, LeftHip, RightHip, LeftKnee, RightKnee, LeftAnkle, RightAnkle, Count,
    }

    public sealed class HandObservation
    {
        public bool Valid;
        public int Chirality;          // -1 the person's left hand, 1 right, 0 unknown
        public float Confidence;
        public readonly Vector3[] Points = new Vector3[HandPoint.Count]; // x, y in pixels (y up), z = confidence

        public void CopyFrom(HandObservation o)
        {
            Valid = o.Valid;
            Chirality = o.Chirality;
            Confidence = o.Confidence;
            System.Array.Copy(o.Points, Points, Points.Length);
        }
    }

    // One processed camera frame of the upper body pass. Joint names are the person's own sides.
    public sealed class BodyObservation
    {
        public const int JointCount = 19;
        public const int HeaderSize = 8;
        public const int HandStride = 3 + HandPoint.Count * 3;

        public double Time;
        public bool Found;
        public int Width, Height;
        public float ProcessMs;
        public int HandCount;
        public readonly Vector3[] Joints = new Vector3[JointCount]; // x, y in pixels (y up), z = confidence
        public readonly HandObservation[] Hands = { new HandObservation(), new HandObservation() };

        public Vector3 this[BodyJoint j] => Joints[(int)j];

        public void Read(float[] raw)
        {
            Found = raw[0] > 0.5f;
            ProcessMs = raw[1];
            Width = (int)raw[2];
            Height = (int)raw[3];
            HandCount = (int)raw[4];
            for (int i = 0; i < JointCount; i++)
            {
                int b = HeaderSize + i * 3;
                Joints[i] = new Vector3(raw[b], raw[b + 1], raw[b + 2]);
            }
            for (int h = 0; h < 2; h++)
            {
                int b = HeaderSize + JointCount * 3 + h * HandStride;
                var hand = Hands[h];
                hand.Valid = raw[b] > 0.5f;
                hand.Chirality = (int)raw[b + 1];
                hand.Confidence = raw[b + 2];
                for (int i = 0; i < HandPoint.Count; i++)
                {
                    int p = b + 3 + i * 3;
                    hand.Points[i] = new Vector3(raw[p], raw[p + 1], raw[p + 2]);
                }
            }
        }

        public void CopyFrom(BodyObservation o)
        {
            Time = o.Time;
            Found = o.Found;
            Width = o.Width;
            Height = o.Height;
            ProcessMs = o.ProcessMs;
            HandCount = o.HandCount;
            System.Array.Copy(o.Joints, Joints, Joints.Length);
            Hands[0].CopyFrom(o.Hands[0]);
            Hands[1].CopyFrom(o.Hands[1]);
        }
    }

    // Result of the (slow) 3D body pass: metres relative to the root, x = the person's left, y up, z towards the camera.
    public sealed class Body3DObservation
    {
        public double Time;
        public bool Found;
        public float ProcessMs;
        public float Height;
        public readonly Vector3[] Joints = new Vector3[(int)Body3DJoint.Count];

        public Vector3 this[Body3DJoint j] => Joints[(int)j];

        public void Read(float[] raw)
        {
            Found = raw[0] > 0.5f;
            ProcessMs = raw[1];
            Height = raw[2];
            for (int i = 0; i < Joints.Length; i++) Joints[i] = new Vector3(raw[4 + i * 3], raw[5 + i * 3], raw[6 + i * 3]);
        }

        public void CopyFrom(Body3DObservation o)
        {
            Time = o.Time;
            Found = o.Found;
            ProcessMs = o.ProcessMs;
            Height = o.Height;
            System.Array.Copy(o.Joints, Joints, Joints.Length);
        }
    }
}
