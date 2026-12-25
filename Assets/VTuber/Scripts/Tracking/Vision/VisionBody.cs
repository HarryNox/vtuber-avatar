#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
using System;
using Unity.Collections;

namespace VTuber.Tracking
{
    // Runs Vision's body and hand pose on the camera frames that the face pass reads back, on worker threads of its own
    // so that the face pass keeps its rate. The 3D body pose is much slower (about 0.1 s) and runs on a third thread at a
    // low rate; it only serves as a depth hint for the arms.
    public sealed class VisionBody
    {
        const double Depth3DInterval = 0.2;
        const int SyncDepth3DEvery = 6;

        public bool Synchronous;

        readonly BodyTracker _results;
        readonly FrameWorker _pose = new FrameWorker("BodyTracker");
        readonly FrameWorker _depth = new FrameWorker("BodyTracker3D");
        float[] _poseOutput, _depthOutput;
        readonly BodyObservation _work = new BodyObservation();
        readonly Body3DObservation _work3D = new Body3DObservation();
        double _lastDepthStart = -1;
        int _syncCount;
        bool _nativeOk = true;
        volatile bool _reset = true;
        bool _has3D;
        bool _syncPending, _syncDepthPending;

        public VisionBody(BodyTracker results) => _results = results;

        public void Start()
        {
            try
            {
                _poseOutput = new float[NativeFace.VT_BodyOutputSize()];
                _depthOutput = new float[NativeFace.VT_Body3DOutputSize()];
                _has3D = NativeFace.VT_Body3DAvailable() != 0;
            }
            catch (Exception e)
            {
                _nativeOk = false;
                _results.Status = "体の認識を初期化できません: " + e.Message;
                return;
            }
            _pose.Start(ProcessPose, System.Threading.ThreadPriority.Normal);
            if (_has3D) _depth.Start(ProcessDepth, System.Threading.ThreadPriority.BelowNormal);
        }

        public void Stop(int timeoutMs = 500)
        {
            // Ask both threads first so a slow 3D request and the 2D pass finish in parallel.
            _pose.RequestStop();
            _depth.RequestStop();
            _pose.Stop(timeoutMs);
            _depth.Stop(timeoutMs);
            _syncPending = _syncDepthPending = false;
        }

        public void Reset()
        {
            _reset = true;
            _syncCount = 0;
            _lastDepthStart = -1;
        }

        // Called on the main thread with each frame that was read back for the face pass.
        public void Submit(NativeArray<byte> data, int width, int height, double time)
        {
            if (!_nativeOk || !_results.Active || !_pose.Running) return;
            _pose.Store(data, width, height, time);
            bool depth = _has3D && _results.Depth3DEnabled && _results.Active;
            if (Synchronous)
            {
                // Processed in parallel with the face pass; the caller waits with WaitSynchronous.
                _pose.Signal();
                _syncPending = true;
                if (depth && _syncCount++ % SyncDepth3DEvery == 0)
                {
                    _depth.Store(data, width, height, time);
                    _depth.Signal();
                    _syncDepthPending = true;
                }
                return;
            }
            _pose.Signal();
            if (depth && !_depth.Busy && (time - _lastDepthStart >= Depth3DInterval || time < _lastDepthStart))
            {
                _lastDepthStart = time;
                _depth.Store(data, width, height, time);
                _depth.Signal();
            }
        }

        public void WaitSynchronous()
        {
            if (_syncPending) _pose.Wait(VisionBackend.VerificationWaitMs);
            if (_syncDepthPending) _depth.Wait(VisionBackend.VerificationWaitMs);
            _syncPending = _syncDepthPending = false;
        }

        unsafe void ProcessPose(byte[] pixels, int width, int height, double time)
        {
            try
            {
                if (_reset)
                {
                    _reset = false;
                    NativeFace.VT_ResetBody();
                }
                int flags = (_results.Active ? 1 : 0) | (_results.HandsEnabled ? 2 : 0);
                fixed (byte* p = pixels)
                fixed (float* o = _poseOutput)
                    NativeFace.VT_ProcessBody(p, width, height, 1, flags, o, _poseOutput.Length);
                _work.Read(_poseOutput);
                _work.Time = time;
                _results.Publish(_work);
            }
            catch (Exception e)
            {
                _nativeOk = false;
                _results.Status = "体の認識でエラー: " + e.Message;
            }
        }

        unsafe void ProcessDepth(byte[] pixels, int width, int height, double time)
        {
            try
            {
                fixed (byte* p = pixels)
                fixed (float* o = _depthOutput)
                    NativeFace.VT_ProcessBody3D(p, width, height, 1, o, _depthOutput.Length);
                _work3D.Read(_depthOutput);
                _work3D.Time = time;
                _results.Publish3D(_work3D);
            }
            catch (Exception e)
            {
                _has3D = false;
                _results.Status = "体の奥行きの推定でエラー: " + e.Message;
            }
        }
    }
}
#endif
