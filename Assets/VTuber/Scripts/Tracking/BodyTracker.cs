using System;
using System.Threading;
using Unity.Collections;
using UnityEngine;

namespace VTuber.Tracking
{
    // Runs Vision's body and hand pose on the camera frames that the face tracker reads back, on worker threads of its own
    // so that the face pass keeps its rate. The 3D body pose is much slower (about 0.1 s) and runs on a third thread at a
    // low rate; it only serves as a depth hint for the arms.
    public sealed class BodyTracker
    {
        const double Depth3DInterval = 0.2;
        const int SyncDepth3DEvery = 6;

        public volatile bool BodyEnabled = true;
        public volatile bool HandsEnabled = true;
        public volatile bool Depth3DEnabled = true;
        public bool Synchronous;

        public float Fps { get; private set; }
        public float ProcessMs { get; private set; }
        public float Fps3D { get; private set; }
        public float ProcessMs3D { get; private set; }
        public string Status { get; private set; } = "";
        public bool Active => BodyEnabled || HandsEnabled;

        readonly Worker _pose = new Worker("BodyTracker");
        readonly Worker _depth = new Worker("BodyTracker3D");
        float[] _poseOutput, _depthOutput;
        readonly object _lock = new object();
        readonly BodyObservation _work = new BodyObservation();
        readonly BodyObservation _latest = new BodyObservation();
        readonly Body3DObservation _work3D = new Body3DObservation();
        readonly Body3DObservation _latest3D = new Body3DObservation();
        int _sequence, _sequence3D;
        int _frames, _frames3D;
        float _timer;
        double _lastDepthStart = -1;
        int _syncCount;
        bool _nativeOk = true;
        volatile bool _reset = true;
        bool _has3D;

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
                Status = "体の認識を初期化できません: " + e.Message;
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
            lock (_lock)
            {
                _latest.Found = false;
                _latest.HandCount = 0;
                _latest.Hands[0].Valid = _latest.Hands[1].Valid = false;
                _latest3D.Found = false;
                _sequence++;
                _sequence3D++;
            }
        }

        // Called on the main thread with each frame that was read back for the face pass.
        public void Submit(NativeArray<byte> data, int width, int height, double time)
        {
            if (!_nativeOk || !Active || !_pose.Running) return;
            _pose.Store(data, width, height, time);
            bool depth = _has3D && Depth3DEnabled && (BodyEnabled || HandsEnabled);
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

        bool _syncPending, _syncDepthPending;

        public void WaitSynchronous()
        {
            if (_syncPending) _pose.Wait(2000);
            if (_syncDepthPending) _depth.Wait(3000);
            _syncPending = _syncDepthPending = false;
        }

        public void Update(float dt)
        {
            _timer += dt;
            if (_timer < 1f) return;
            Fps = Interlocked.Exchange(ref _frames, 0) / _timer;
            Fps3D = Interlocked.Exchange(ref _frames3D, 0) / _timer;
            _timer = 0f;
        }

        public bool TryGetLatest(ref int lastSequence, BodyObservation destination)
        {
            lock (_lock)
            {
                if (_sequence == lastSequence) return false;
                lastSequence = _sequence;
                destination.CopyFrom(_latest);
                return true;
            }
        }

        public bool TryGetLatest3D(ref int lastSequence, Body3DObservation destination)
        {
            lock (_lock)
            {
                if (_sequence3D == lastSequence) return false;
                lastSequence = _sequence3D;
                destination.CopyFrom(_latest3D);
                return true;
            }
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
                int flags = (BodyEnabled || HandsEnabled ? 1 : 0) | (HandsEnabled ? 2 : 0);
                fixed (byte* p = pixels)
                fixed (float* o = _poseOutput)
                    NativeFace.VT_ProcessBody(p, width, height, 1, flags, o, _poseOutput.Length);
                _work.Read(_poseOutput);
                _work.Time = time;
                lock (_lock)
                {
                    _latest.CopyFrom(_work);
                    _sequence++;
                }
                ProcessMs = _work.ProcessMs;
                Interlocked.Increment(ref _frames);
            }
            catch (Exception e)
            {
                _nativeOk = false;
                Status = "体の認識でエラー: " + e.Message;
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
                lock (_lock)
                {
                    _latest3D.CopyFrom(_work3D);
                    _sequence3D++;
                }
                ProcessMs3D = _work3D.ProcessMs;
                Interlocked.Increment(ref _frames3D);
            }
            catch (Exception e)
            {
                _has3D = false;
                Status = "体の奥行きの推定でエラー: " + e.Message;
            }
        }

        // A thread that processes the most recent frame handed to it; frames that arrive while it is busy replace each other.
        sealed class Worker
        {
            readonly string _name;
            Thread _thread;
            Action<byte[], int, int, double> _process;
            readonly AutoResetEvent _signal = new AutoResetEvent(false);
            readonly ManualResetEvent _done = new ManualResetEvent(true);
            readonly object _pixelLock = new object();
            volatile bool _running;
            volatile bool _busy;
            byte[] _ready, _pixels;
            int _readyWidth, _readyHeight;
            double _readyTime;
            bool _readyValid;

            public Worker(string name) => _name = name;
            public bool Busy => _busy;

            public void Start(Action<byte[], int, int, double> process, System.Threading.ThreadPriority priority)
            {
                _process = process;
                _running = true;
                _thread = new Thread(Loop) { IsBackground = true, Name = _name, Priority = priority };
                _thread.Start();
            }

            public bool Running => _thread != null && _running;

            public void RequestStop()
            {
                _running = false;
                _signal.Set();
            }

            public void Stop(int timeoutMs)
            {
                if (_thread == null) return;
                RequestStop();
                _thread.Join(timeoutMs);
                _thread = null;
                _done.Set();
            }

            public void Store(NativeArray<byte> data, int width, int height, double time)
            {
                lock (_pixelLock)
                {
                    if (_ready == null || _ready.Length != data.Length) _ready = new byte[data.Length];
                    data.CopyTo(_ready);
                    _readyWidth = width;
                    _readyHeight = height;
                    _readyTime = time;
                    _readyValid = true;
                }
            }

            public void Signal()
            {
                _done.Reset();
                _signal.Set();
            }

            public void Wait(int milliseconds) => _done.WaitOne(milliseconds);

            void Loop()
            {
                while (_running)
                {
                    _signal.WaitOne();
                    while (_running)
                    {
                        int w, h;
                        double t;
                        lock (_pixelLock)
                        {
                            if (!_readyValid) break;
                            (_pixels, _ready) = (_ready, _pixels);
                            w = _readyWidth;
                            h = _readyHeight;
                            t = _readyTime;
                            _readyValid = false;
                        }
                        _busy = true;
                        _process(_pixels, w, h, t);
                        _busy = false;
                    }
                    _done.Set();
                }
            }
        }
    }
}
