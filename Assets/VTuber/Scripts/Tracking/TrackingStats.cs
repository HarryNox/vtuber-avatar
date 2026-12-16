using System;
using UnityEngine;

namespace VTuber.Tracking
{
    // Summary of the recent tracking, for the settings screen and the log.
    public struct TrackingStats
    {
        public int Frames;
        public float Seconds;
        // Share of the analysed frames in which no usable face was found.
        public float LostRatio;
        // Mean frame-to-frame shake of the landmarks (second difference), in percent of the distance between the eyes.
        public float Jitter;
        public float Quality;
        public float Brightness;
        public float Gain;
        public float Noise;
        public float SmoothedRatio;
    }

    // Rolling record of the last analysed frames. Add runs on the tracking thread, Summarize on the main thread.
    public sealed class TrackingStatsWindow
    {
        struct Entry
        {
            public double Time;
            public bool Found;
            public float Jitter, Quality, Brightness, Gain, Noise;
            public bool Smoothed;
        }

        // A jump larger than this (a re-detection after a loss, a wrong face) says nothing about the shake of the points.
        const float MaxJitter = 50f;

        readonly Entry[] _entries;
        readonly object _lock = new object();
        int _next, _count;

        readonly float[][] _history = { new float[2 * TotalPoints], new float[2 * TotalPoints], new float[2 * TotalPoints] };
        readonly int[] _historyPoints = new int[3];
        int _historyCount;
        const int TotalPoints = NativeFace.RegionCount * NativeFace.MaxPoints;

        public TrackingStatsWindow(int capacity) => _entries = new Entry[capacity];

        public void Clear()
        {
            lock (_lock)
            {
                _next = 0;
                _count = 0;
            }
        }

        public void ResetHistory() => _historyCount = 0;

        // Records one analysed frame and returns its landmark jitter (NaN when it cannot be measured).
        public float Add(float[] output, in FaceObservation o)
        {
            float jitter = float.NaN;
            if (o.Found && o.EyeDistancePixels > 1f)
            {
                // Keep the last three frames' landmarks in eye-distance units; same point count means the same layout.
                var current = _history[2];
                _history[2] = _history[1];
                _history[1] = _history[0];
                _history[0] = current;
                _historyPoints[2] = _historyPoints[1];
                _historyPoints[1] = _historyPoints[0];
                int n = 0;
                float inv = 1f / o.EyeDistancePixels;
                for (int r = 0; r < NativeFace.RegionCount; r++)
                {
                    int b = NativeFace.HeaderSize + r * NativeFace.RegionStride;
                    int count = (int)output[b];
                    for (int i = 0; i < count; i++)
                    {
                        current[n * 2] = output[b + 1 + i * 2] * inv;
                        current[n * 2 + 1] = output[b + 2 + i * 2] * inv;
                        n++;
                    }
                }
                _historyPoints[0] = n;
                _historyCount = Math.Min(3, _historyCount + 1);
                if (_historyCount == 3 && _historyPoints[1] == n && _historyPoints[2] == n && n > 0)
                {
                    double sum = 0;
                    for (int i = 0; i < n; i++)
                    {
                        float dx = _history[0][i * 2] - 2f * _history[1][i * 2] + _history[2][i * 2];
                        float dy = _history[0][i * 2 + 1] - 2f * _history[1][i * 2 + 1] + _history[2][i * 2 + 1];
                        sum += Math.Sqrt(dx * dx + dy * dy);
                    }
                    jitter = Mathf.Min(MaxJitter, (float)(sum / n * 100.0));
                }
            }
            else
            {
                _historyCount = 0;
            }

            lock (_lock)
            {
                _entries[_next] = new Entry
                {
                    Time = o.Time, Found = o.Found, Jitter = jitter, Quality = o.Found ? o.Quality : 0f,
                    Brightness = o.Brightness, Gain = o.Gain, Noise = o.Noise, Smoothed = o.Smoothed,
                };
                _next = (_next + 1) % _entries.Length;
                _count = Math.Min(_entries.Length, _count + 1);
            }
            return jitter;
        }

        public TrackingStats Summarize()
        {
            var s = new TrackingStats();
            lock (_lock)
            {
                if (_count == 0) return s;
                int found = 0, jitterCount = 0, smoothed = 0, measured = 0;
                double jitter = 0, quality = 0, brightness = 0, gain = 0, noise = 0, first = double.MaxValue, last = double.MinValue;
                for (int i = 0; i < _count; i++)
                {
                    var e = _entries[i];
                    first = Math.Min(first, e.Time);
                    last = Math.Max(last, e.Time);
                    if (e.Found)
                    {
                        found++;
                        quality += e.Quality;
                    }
                    if (!float.IsNaN(e.Jitter))
                    {
                        jitter += e.Jitter;
                        jitterCount++;
                    }
                    if (e.Brightness >= 0f)
                    {
                        brightness += e.Brightness;
                        gain += e.Gain;
                        noise += Math.Max(0f, e.Noise);
                        measured++;
                    }
                    if (e.Smoothed) smoothed++;
                }
                s.Frames = _count;
                s.Seconds = (float)Math.Max(0, last - first);
                s.LostRatio = 1f - found / (float)_count;
                s.Quality = found > 0 ? (float)(quality / found) : 0f;
                s.Jitter = jitterCount > 0 ? (float)(jitter / jitterCount) : float.NaN;
                s.Brightness = measured > 0 ? (float)(brightness / measured) : -1f;
                s.Gain = measured > 0 ? (float)(gain / measured) : 1f;
                s.Noise = measured > 0 ? (float)(noise / measured) : 0f;
                s.SmoothedRatio = smoothed / (float)_count;
            }
            return s;
        }
    }
}
