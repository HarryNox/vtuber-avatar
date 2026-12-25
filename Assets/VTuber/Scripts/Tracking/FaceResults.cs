using System;
using System.Threading;

namespace VTuber.Tracking
{
    // The latest face measurement of the tracking backend. Published from any thread, read on the main thread.
    public sealed class FaceResults
    {
        // Rolling statistics; the backend adds every analysed frame, found or not.
        public readonly TrackingStatsWindow Window = new TrackingStatsWindow(900);
        public float ProcessMs { get; private set; }
        public int Sequence => _sequence;

        readonly object _lock = new object();
        readonly float[] _landmarks = new float[FaceLayout.BufferSize];
        FaceObservation _latest;
        int _sequence;
        int _width, _height;
        int _frames;

        // landmarks is a buffer in FaceLayout for a picture of width x height pixels.
        public void Publish(in FaceObservation observation, float[] landmarks, int width, int height)
        {
            lock (_lock)
            {
                _latest = observation;
                _sequence++;
                Array.Copy(landmarks, _landmarks, _landmarks.Length);
                _width = width;
                _height = height;
            }
            ProcessMs = observation.ProcessMs;
            Interlocked.Increment(ref _frames);
        }

        public void Clear()
        {
            Window.Clear();
            lock (_lock)
            {
                _latest = default;
                _sequence++;
            }
        }

        public bool TryGetLatest(ref int lastSequence, out FaceObservation observation)
        {
            lock (_lock)
            {
                observation = _latest;
                if (_sequence == lastSequence) return false;
                lastSequence = _sequence;
                return true;
            }
        }

        public void CopyLandmarks(float[] destination, out int width, out int height)
        {
            lock (_lock)
            {
                Array.Copy(_landmarks, destination, Math.Min(destination.Length, _landmarks.Length));
                width = _width;
                height = _height;
            }
        }

        // Number of frames published since the last call.
        public int TakeFrameCount() => Interlocked.Exchange(ref _frames, 0);
    }
}
