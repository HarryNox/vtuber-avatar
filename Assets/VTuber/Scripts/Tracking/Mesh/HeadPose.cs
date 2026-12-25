using UnityEngine;

namespace VTuber.Tracking
{
    // Head rotation from the face mesh: the best fit of MediaPipe's canonical face (its rigid points, which hardly move
    // with the expression) to the measured 3D points.
    public static class HeadPose
    {
        // Landmark, weight and position (cm, x = image right for a face looking at the camera, y up, z towards the camera),
        // from MediaPipe's geometry_pipeline_metadata_landmarks.pbtxt.
        static readonly (int index, float weight, float x, float y, float z)[] Rigid =
        {
            (4, 0.070910f, 0.0000f, -0.4632f, 7.5866f), (6, 0.032100f, 0.0000f, 2.4733f, 5.7886f), (10, 0.008447f, 0.0000f, 8.2618f, 4.4815f),
            (33, 0.058724f, -4.4459f, 2.6640f, 3.1734f), (54, 0.007667f, -6.2793f, 6.6154f, 1.4259f), (67, 0.009078f, -3.5240f, 8.0060f, 3.7292f),
            (117, 0.009792f, -5.2587f, 0.9458f, 2.9743f), (119, 0.014565f, -3.3007f, 0.8616f, 3.8728f), (121, 0.018591f, -1.8207f, 1.4680f, 4.2241f),
            (127, 0.005198f, -7.7431f, 2.3650f, -2.0052f), (129, 0.120625f, -1.7858f, -0.9783f, 4.8505f), (132, 0.005560f, -7.2709f, -2.8909f, -2.2525f),
            (133, 0.053286f, -1.8564f, 2.5852f, 3.7579f), (136, 0.066890f, -5.0853f, -7.1786f, 0.7147f), (143, 0.014817f, -6.4076f, 2.2360f, 1.5608f),
            (147, 0.014263f, -6.2349f, -1.9444f, 1.6635f), (198, 0.025462f, -1.2468f, 0.2303f, 5.6810f), (205, 0.047252f, -3.8329f, -1.5373f, 4.1377f),
            (263, 0.058724f, 4.4459f, 2.6640f, 3.1734f), (284, 0.007667f, 6.2793f, 6.6154f, 1.4259f), (297, 0.009078f, 3.5240f, 8.0060f, 3.7292f),
            (346, 0.009792f, 5.2587f, 0.9458f, 2.9743f), (348, 0.014565f, 3.3007f, 0.8616f, 3.8728f), (350, 0.018591f, 1.8207f, 1.4680f, 4.2241f),
            (356, 0.005198f, 7.7431f, 2.3650f, -2.0052f), (358, 0.120625f, 1.7858f, -0.9783f, 4.8505f), (361, 0.005560f, 7.2709f, -2.8909f, -2.2525f),
            (362, 0.053286f, 1.8564f, 2.5852f, 3.7579f), (365, 0.066890f, 5.0853f, -7.1786f, 0.7147f), (372, 0.014817f, 6.4076f, 2.2360f, 1.5608f),
            (376, 0.014263f, 6.2349f, -1.9444f, 1.6635f), (420, 0.025462f, 1.2468f, 0.2303f, 5.6810f), (425, 0.047252f, 3.8329f, -1.5373f, 4.1377f),
        };

        static readonly Matrix4x4 Identity = Matrix4x4.identity;

        // points: x, y in pixels (y up) and z in the same scale, growing towards the camera.
        public static Quaternion Fit(Vector3[] points)
        {
            Vector3 meanA = Vector3.zero, meanB = Vector3.zero;
            float total = 0f;
            foreach (var r in Rigid)
            {
                meanA += r.weight * new Vector3(r.x, r.y, r.z);
                meanB += r.weight * points[r.index];
                total += r.weight;
            }
            meanA /= total;
            meanB /= total;
            // Horn's method: the rotation is the eigenvector of the largest eigenvalue of a 4x4 matrix of the covariances.
            float xx = 0f, xy = 0f, xz = 0f, yx = 0f, yy = 0f, yz = 0f, zx = 0f, zy = 0f, zz = 0f;
            foreach (var r in Rigid)
            {
                var a = new Vector3(r.x, r.y, r.z) - meanA;
                var b = (points[r.index] - meanB) * r.weight;
                xx += a.x * b.x; xy += a.x * b.y; xz += a.x * b.z;
                yx += a.y * b.x; yy += a.y * b.y; yz += a.y * b.z;
                zx += a.z * b.x; zy += a.z * b.y; zz += a.z * b.z;
            }
            var n = Identity;
            n.m00 = xx + yy + zz; n.m11 = xx - yy - zz; n.m22 = -xx + yy - zz; n.m33 = -xx - yy + zz;
            n.m01 = n.m10 = yz - zy; n.m02 = n.m20 = zx - xz; n.m03 = n.m30 = xy - yx;
            n.m12 = n.m21 = xy + yx; n.m13 = n.m31 = zx + xz; n.m23 = n.m32 = yz + zy;
            var q = LargestEigenvector(n);
            return new Quaternion(q.y, q.z, q.w, q.x);
        }

        // Jacobi rotations on a symmetric matrix.
        static Vector4 LargestEigenvector(Matrix4x4 a)
        {
            var v = Identity;
            for (int sweep = 0; sweep < 12; sweep++)
            {
                float off = 0f;
                for (int p = 0; p < 3; p++)
                    for (int q = p + 1; q < 4; q++) off += Mathf.Abs(a[p, q]);
                if (off < 1e-9f * (Mathf.Abs(a.m00) + Mathf.Abs(a.m11) + Mathf.Abs(a.m22) + Mathf.Abs(a.m33))) break;
                for (int p = 0; p < 3; p++)
                    for (int q = p + 1; q < 4; q++)
                    {
                        if (Mathf.Abs(a[p, q]) < 1e-20f) continue;
                        float theta = (a[q, q] - a[p, p]) / (2f * a[p, q]);
                        float t = (theta >= 0f ? 1f : -1f) / (Mathf.Abs(theta) + Mathf.Sqrt(theta * theta + 1f));
                        float c = 1f / Mathf.Sqrt(t * t + 1f), s = t * c;
                        for (int k = 0; k < 4; k++)
                        {
                            float kp = a[k, p], kq = a[k, q];
                            a[k, p] = c * kp - s * kq;
                            a[k, q] = s * kp + c * kq;
                        }
                        for (int k = 0; k < 4; k++)
                        {
                            float pk = a[p, k], qk = a[q, k];
                            a[p, k] = c * pk - s * qk;
                            a[q, k] = s * pk + c * qk;
                            float vp = v[k, p], vq = v[k, q];
                            v[k, p] = c * vp - s * vq;
                            v[k, q] = s * vp + c * vq;
                        }
                    }
            }
            int best = 0;
            for (int i = 1; i < 4; i++)
                if (a[i, i] > a[best, best]) best = i;
            var e = v.GetColumn(best);
            return e.x < 0f ? -e : e;
        }
    }
}
