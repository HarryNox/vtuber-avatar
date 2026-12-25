using Unity.InferenceEngine;
using UnityEngine;

namespace VTuber.Tracking
{
    // MediaPipe's pose models: 33 body points in the picture and in metres, and how they become the observations that
    // BodySolver was tuned for.
    public sealed class MeshBody
    {
        const int Points = 33, AllPoints = 39, Stride = 5;
        // Layout of the joined output.
        const int PresenceAt = AllPoints * Stride, WorldAt = PresenceAt + 1;
        public const float MinPresence = 0.5f;

        const int Nose = 0, LeftEye = 2, RightEye = 5, LeftEar = 7, RightEar = 8, LeftShoulder = 11, RightShoulder = 12, LeftElbow = 13, RightElbow = 14,
            LeftWrist = 15, RightWrist = 16, LeftHip = 23, RightHip = 24, LeftKnee = 25, RightKnee = 26, LeftAnkle = 27, RightAnkle = 28, AuxCenter = 33, AuxTop = 34;

        readonly Vector3[] _picture = new Vector3[Points];   // pixels, y up, z = confidence
        readonly Vector3[] _world = new Vector3[Points];     // metres, x = the person's left, y up, z towards the camera

        public static MeshModel CreateModel(string name) => new MeshModel(name, 256,
            outputs => new[] { MeshModel.Join(outputs[0], outputs[1], outputs[4]), outputs[3] }, signedInput: false, zeroOutside: false);

        public static MeshModel CreateDetectorModel() => new MeshModel("pose_detector", 224, MeshModel.Join2, signedInput: true, zeroOutside: true);
        public static AnchorDetector CreateDetector() => new AnchorDetector(224, 0.5f, 4, 8, 16, 32, 32, 32);

        // The detector gives the middle of the hips (point 0) and a point on the circle around the whole body (point 1).
        public static Region RegionOf(in Detection d, in Region source) =>
            Around(source.Map(d.Points[0].x, d.Points[0].y), source.Map(d.Points[1].x, d.Points[1].y));

        static Region Around(Vector2 center, Vector2 edge)
        {
            float size = 2f * Vector2.Distance(center, edge);
            return new Region(center, size, size, Region.AngleTo(center, edge, 90f)).ShiftedSquare(1.25f, 0f);
        }

        // Returns the presence of a body; next is where to look in the following picture.
        public float Read(float[] raw, in Region region, int size, int pictureHeight, out Region next)
        {
            float cos = Mathf.Cos(region.Angle), sin = Mathf.Sin(region.Angle);
            for (int i = 0; i < Points; i++)
            {
                int b = i * Stride, w = WorldAt + i * 3;
                var p = region.Map(raw[b] / size, raw[b + 1] / size);
                float visible = Sigmoid(raw[b + 3]), inside = Sigmoid(raw[b + 4]);
                bool elbow = i == LeftElbow || i == RightElbow;
                _picture[i] = new Vector3(p.x, pictureHeight - p.y, elbow ? ElbowConfidence(visible, inside) : visible * inside);
                _world[i] = new Vector3(cos * raw[w] - sin * raw[w + 1], -(sin * raw[w] + cos * raw[w + 1]), -raw[w + 2]);
            }
            next = Around(region.Map(raw[AuxCenter * Stride] / size, raw[AuxCenter * Stride + 1] / size),
                          region.Map(raw[AuxTop * Stride] / size, raw[AuxTop * Stride + 1] / size));
            return raw[PresenceAt];
        }

        static float Sigmoid(float x) => 1f / (1f + Mathf.Exp(-x));

        public float ShoulderWidth => Vector2.Distance(_picture[LeftShoulder], _picture[RightShoulder]);

        // The middle of the hand (pixels, y down) when the wrist is clearly visible: a little further along the forearm.
        public bool HandArea(bool left, int pictureHeight, out Vector2 center)
        {
            Vector3 wrist = _picture[left ? LeftWrist : RightWrist], elbow = _picture[left ? LeftElbow : RightElbow];
            center = (Vector2)wrist + ((Vector2)(wrist - elbow)).normalized * (0.15f * ShoulderWidth);
            center.y = pictureHeight - center.y;
            return wrist.z > 0.5f;
        }

        public void Observe(BodyObservation o)
        {
            o.Found = true;
            var j = o.Joints;
            j[(int)BodyJoint.Nose] = _picture[Nose];
            j[(int)BodyJoint.LeftEye] = _picture[LeftEye];
            j[(int)BodyJoint.RightEye] = _picture[RightEye];
            j[(int)BodyJoint.LeftEar] = _picture[LeftEar];
            j[(int)BodyJoint.RightEar] = _picture[RightEar];
            j[(int)BodyJoint.LeftShoulder] = _picture[LeftShoulder];
            j[(int)BodyJoint.RightShoulder] = _picture[RightShoulder];
            j[(int)BodyJoint.Neck] = Middle(_picture[LeftShoulder], _picture[RightShoulder]);
            j[(int)BodyJoint.LeftElbow] = _picture[LeftElbow];
            j[(int)BodyJoint.RightElbow] = _picture[RightElbow];
            j[(int)BodyJoint.LeftWrist] = _picture[LeftWrist];
            j[(int)BodyJoint.RightWrist] = _picture[RightWrist];
            j[(int)BodyJoint.LeftHip] = _picture[LeftHip];
            j[(int)BodyJoint.RightHip] = _picture[RightHip];
            j[(int)BodyJoint.Root] = Middle(_picture[LeftHip], _picture[RightHip]);
            j[(int)BodyJoint.LeftKnee] = _picture[LeftKnee];
            j[(int)BodyJoint.RightKnee] = _picture[RightKnee];
            j[(int)BodyJoint.LeftAnkle] = _picture[LeftAnkle];
            j[(int)BodyJoint.RightAnkle] = _picture[RightAnkle];
        }

        // The model calls an elbow behind the other arm or the body hidden, but still places it well. How sure it is that the
        // elbow is inside the picture tells good places from wrong ones much better.
        static float ElbowConfidence(float visible, float inside) => Mathf.Min(1f, 1.5f * inside * inside * inside * Mathf.Pow(visible, 0.15f));

        static Vector3 Middle(Vector3 a, Vector3 b) => new Vector3((a.x + b.x) * 0.5f, (a.y + b.y) * 0.5f, Mathf.Min(a.z, b.z));

        public void Observe3D(Body3DObservation o)
        {
            o.Found = true;
            o.Height = 0f;
            var j = o.Joints;
            j[(int)Body3DJoint.LeftShoulder] = _world[LeftShoulder];
            j[(int)Body3DJoint.RightShoulder] = _world[RightShoulder];
            j[(int)Body3DJoint.CenterShoulder] = (_world[LeftShoulder] + _world[RightShoulder]) * 0.5f;
            j[(int)Body3DJoint.LeftElbow] = _world[LeftElbow];
            j[(int)Body3DJoint.RightElbow] = _world[RightElbow];
            j[(int)Body3DJoint.LeftWrist] = _world[LeftWrist];
            j[(int)Body3DJoint.RightWrist] = _world[RightWrist];
            j[(int)Body3DJoint.LeftHip] = _world[LeftHip];
            j[(int)Body3DJoint.RightHip] = _world[RightHip];
            j[(int)Body3DJoint.Root] = (_world[LeftHip] + _world[RightHip]) * 0.5f;
            j[(int)Body3DJoint.Spine] = (j[(int)Body3DJoint.Root] + j[(int)Body3DJoint.CenterShoulder]) * 0.5f;
            j[(int)Body3DJoint.CenterHead] = (_world[LeftEar] + _world[RightEar]) * 0.5f;
            j[(int)Body3DJoint.TopHead] = j[(int)Body3DJoint.CenterHead];
            j[(int)Body3DJoint.LeftKnee] = _world[LeftKnee];
            j[(int)Body3DJoint.RightKnee] = _world[RightKnee];
            j[(int)Body3DJoint.LeftAnkle] = _world[LeftAnkle];
            j[(int)Body3DJoint.RightAnkle] = _world[RightAnkle];
        }
    }
}
