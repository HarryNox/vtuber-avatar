using System;
using System.Runtime.InteropServices;
using System.Text;

namespace VTuber.Tracking
{
    public static class NativeFace
    {
        const string Lib = "VTFaceTracker";

        public const int HeaderSize = 17;
        public const int RegionCount = 12;
        public const int MaxPoints = 40;
        public const int RegionStride = 1 + MaxPoints * 2;

        [DllImport(Lib)] public static extern int VT_OutputSize();
        [DllImport(Lib)] public static extern unsafe int VT_Process(byte* rgba, int width, int height, int flipRows, float* output, int outputCapacity);
        [DllImport(Lib)] public static extern void VT_SetOption(int key, float value);
        [DllImport(Lib)] public static extern void VT_ResetTracking();
        [DllImport(Lib)] public static extern int VT_CameraAuthStatus();
        [DllImport(Lib)] public static extern void VT_BeginLatencyCriticalActivity();
        [DllImport(Lib)] public static extern int VT_MicrophoneAuthStatus();
        [DllImport(Lib)] public static extern void VT_RequestCameraAndMicrophone();
        [DllImport(Lib)] public static extern int VT_BodyOutputSize();
        [DllImport(Lib)] public static extern unsafe int VT_ProcessBody(byte* rgba, int width, int height, int flipRows, int flags, float* output, int outputCapacity);
        [DllImport(Lib)] public static extern int VT_Body3DOutputSize();
        [DllImport(Lib)] public static extern int VT_Body3DAvailable();
        [DllImport(Lib)] public static extern unsafe int VT_ProcessBody3D(byte* rgba, int width, int height, int flipRows, float* output, int outputCapacity);
        [DllImport(Lib)] public static extern void VT_ResetBody();
        [DllImport(Lib)] static extern int VT_OpenFileDialog(byte[] title, byte[] extensions, byte[] outPath, int outCapacity);

        public static string OpenFileDialog(string title, string extensions)
        {
            var buffer = new byte[4096];
            int length = VT_OpenFileDialog(Utf8(title), Utf8(extensions), buffer, buffer.Length);
            return length > 0 ? Encoding.UTF8.GetString(buffer, 0, length) : null;
        }

        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes((s ?? "") + "\0");
    }

    // Indices of the per-frame values in front of the landmarks (see Native/VTFaceTracker.m).
    public static class FaceHeader
    {
        public const int Found = 0, Yaw = 1, Pitch = 2, Roll = 3, LandmarkConfidence = 4, BoxX = 5, BoxY = 6, BoxW = 7, BoxH = 8, ProcessMs = 9;
        public const int Precision = 10, DetectorConfidence = 11, Brightness = 12, Gain = 13, Noise = 14, Smoothed = 15, BorderMargin = 16;
    }

    // Keys for NativeFace.VT_SetOption.
    public enum FaceOption { Enhance = 0, EnhanceTarget = 1, DenoiseFrom = 2 }

    public enum FaceRegion
    {
        Contour, EyeA, EyeB, BrowA, BrowB, Nose, NoseCrest, MedianLine, OuterLips, InnerLips, PupilA, PupilB
    }
}
