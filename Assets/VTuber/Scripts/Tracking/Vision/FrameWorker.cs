#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
using System;
using System.Threading;
using Unity.Collections;

namespace VTuber.Tracking
{
    // A thread that processes the most recent frame handed to it; frames that arrive while it is busy replace each other.
    sealed class FrameWorker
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

        public FrameWorker(string name) => _name = name;
        public bool Busy => _busy;
        // Working on one frame while the next one already waits.
        public bool Backlogged => _busy && _readyValid;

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

        public void Discard()
        {
            lock (_pixelLock) _readyValid = false;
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
#endif
