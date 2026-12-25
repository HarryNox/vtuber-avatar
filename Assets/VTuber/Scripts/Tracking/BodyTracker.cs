using System.Threading;

namespace VTuber.Tracking
{
    // What the app wants to know about the upper body, and the latest measurements of the tracking backend. Published from
    // any thread, read on the main thread.
    public sealed class BodyTracker
    {
        // What the backend should look for (set by the app, read by the backend).
        public volatile bool BodyEnabled = true;
        public volatile bool HandsEnabled = true;
        public volatile bool Depth3DEnabled = true;
        public bool Active => BodyEnabled || HandsEnabled;

        public float Fps { get; private set; }
        public float ProcessMs { get; private set; }
        public float Fps3D { get; private set; }
        public float ProcessMs3D { get; private set; }
        public string Status { get; set; } = "";

        readonly object _lock = new object();
        readonly BodyObservation _latest = new BodyObservation();
        readonly Body3DObservation _latest3D = new Body3DObservation();
        int _sequence, _sequence3D;
        int _frames, _frames3D;
        float _timer;

        public void Publish(BodyObservation observation)
        {
            lock (_lock)
            {
                _latest.CopyFrom(observation);
                _sequence++;
            }
            ProcessMs = observation.ProcessMs;
            Interlocked.Increment(ref _frames);
        }

        public void Publish3D(Body3DObservation observation)
        {
            lock (_lock)
            {
                _latest3D.CopyFrom(observation);
                _sequence3D++;
            }
            ProcessMs3D = observation.ProcessMs;
            Interlocked.Increment(ref _frames3D);
        }

        public void Clear()
        {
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
    }
}
