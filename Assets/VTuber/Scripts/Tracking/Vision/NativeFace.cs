#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace VTuber.Tracking
{
    // Entry points of the macOS plugin (Native/VTFaceTracker.m).
    public static class NativeFace
    {
        const string Lib = "VTFaceTracker";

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

    // Keys for NativeFace.VT_SetOption.
    public enum FaceOption { Enhance = 0, EnhanceTarget = 1, DenoiseFrom = 2 }
}
#endif
