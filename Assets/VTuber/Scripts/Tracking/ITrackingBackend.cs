using UnityEngine;

namespace VTuber.Tracking
{
    public enum TrackingBackendKind
    {
        Auto = 0,
        Vision = 1, // Apple Vision through the native plugin (macOS)
        Mesh = 2,   // MediaPipe models on the GPU through Unity Sentis (any platform)
    }

    // Finds the face, the upper body and the hands in the camera pictures that FaceTracker hands over.
    //
    // A backend publishes what it measured to the two mailboxes it gets in Start: FaceObservation to FaceResults, and
    // BodyObservation / Body3DObservation to BodyTracker. Everything after that (FaceSolver, BodySolver, the avatar) is
    // the same for every platform, so a backend has to keep the units and scales documented on those types.
    // All methods are called on the main thread.
    public interface ITrackingBackend
    {
        TrackingBackendKind Kind { get; }

        // Width in pixels of the picture the backend wants next. FaceTracker scales the camera picture to it.
        int PictureWidth { get; }
        // Whether Submit may be called now. Frames that arrive while this is false replace each other.
        bool CanAccept { get; }
        // Empty, or the reason why the backend does not work (shown in the settings screen).
        string Status { get; }

        void Start(FaceResults face, BodyTracker body);
        // Finishes the work in flight (waiting at most this long for each part) and releases everything. May be called twice.
        void Stop(int timeoutMs);
        // The picture source changed: forget everything learned from the previous frames.
        void Reset();
        // Called once per rendered frame, before a Submit.
        void Update();
        // Hands over an upright picture that stays valid only during the call. With synchronous set (verification mode) the
        // results of this picture are published before the call returns.
        void Submit(RenderTexture picture, double time, bool synchronous);
    }

    public static class TrackingBackends
    {
        public static bool VisionAvailable =>
#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
            true;
#else
            false;
#endif

        public static bool MeshAvailable => MeshBackend.Supported;

        // The backend that is really used for a setting: Vision on macOS unless chosen otherwise, the mesh models elsewhere.
        public static TrackingBackendKind Resolve(TrackingBackendKind wanted)
        {
            if (wanted == TrackingBackendKind.Mesh && MeshAvailable) return TrackingBackendKind.Mesh;
            return VisionAvailable ? TrackingBackendKind.Vision : TrackingBackendKind.Mesh;
        }

        public static ITrackingBackend Create(TrackingBackendKind kind)
        {
#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
            if (kind == TrackingBackendKind.Vision) return new VisionBackend();
#endif
            return new MeshBackend();
        }

        public static string Label(TrackingBackendKind kind) => kind == TrackingBackendKind.Vision ? "Apple Vision" : "MediaPipe（GPU）";
    }
}
