using System;
using System.Runtime.InteropServices;
using System.Text;

namespace VTuber.Tracking
{
    public static class NativeFace
    {
        const string Lib = "VTFaceTracker";

        public const int HeaderSize = 10;
        public const int RegionCount = 12;
        public const int MaxPoints = 40;
        public const int RegionStride = 1 + MaxPoints * 2;

        [DllImport(Lib)] public static extern int VT_OutputSize();
        [DllImport(Lib)] public static extern unsafe int VT_Process(byte* rgba, int width, int height, int flipRows, float* output, int outputCapacity);
        [DllImport(Lib)] public static extern int VT_CameraAuthStatus();
        [DllImport(Lib)] public static extern void VT_BeginLatencyCriticalActivity();
        [DllImport(Lib)] public static extern int VT_MicrophoneAuthStatus();
        [DllImport(Lib)] public static extern void VT_RequestCameraAndMicrophone();
        [DllImport(Lib)] static extern int VT_OpenFileDialog(byte[] title, byte[] extensions, byte[] outPath, int outCapacity);

        public static string OpenFileDialog(string title, string extensions)
        {
            var buffer = new byte[4096];
            int length = VT_OpenFileDialog(Utf8(title), Utf8(extensions), buffer, buffer.Length);
            return length > 0 ? Encoding.UTF8.GetString(buffer, 0, length) : null;
        }

        static byte[] Utf8(string s) => Encoding.UTF8.GetBytes((s ?? "") + "\0");
    }

    public enum FaceRegion
    {
        Contour, EyeA, EyeB, BrowA, BrowB, Nose, NoseCrest, MedianLine, OuterLips, InnerLips, PupilA, PupilB
    }
}
