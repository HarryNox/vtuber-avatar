using System;
using UnityEngine;

namespace VTuber.Audio
{
    // Estimates loudness and Japanese vowel (a, i, u, e, o) probabilities from a mono stream.
    // The LPC spectral envelope is matched against formant templates over a range of vocal-tract scales.
    public sealed class VowelAnalyzer
    {
        public const int VowelCount = 5;
        public const int A = 0, I = 1, U = 2, E = 3, O = 4;

        const int TargetRate = 12000;
        const int FrameSize = 512;
        const int Order = 14;
        const float MinFreq = 200f, MaxFreq = 3600f, FreqStep = 25f;

        static readonly float[,] Formants =
        {
            { 760f, 1220f, 2600f },
            { 300f, 2250f, 3000f },
            { 340f, 1350f, 2400f },
            { 470f, 1950f, 2650f },
            { 480f, 860f, 2600f },
        };
        static readonly float[] Bandwidths = { 90f, 110f, 160f };
        static readonly float[] Scales = { 0.85f, 0.9f, 0.95f, 1f, 1.05f, 1.1f, 1.15f, 1.2f, 1.25f, 1.3f, 1.35f, 1.4f };

        public float Level { get; private set; }
        public float Db { get; private set; } = -120f;
        public float NoiseFloorDb { get; private set; } = -60f;
        public readonly float[] Probabilities = new float[VowelCount];
        public float BestScale { get; private set; } = 1f;

        public float FormantScale = 1.1f;
        public float NoiseGate = 0.3f;
        public float Gain = 1f;

        readonly float[] _ring = new float[FrameSize * 4];
        int _ringPos;
        int _decimation = 4;
        int _decimCounter;
        float _decimAccum;
        int _inputRate;
        Biquad _lowpass;

        readonly float[] _frame = new float[FrameSize];
        readonly float[] _window = new float[FrameSize];
        readonly double[] _autocorr = new double[Order + 1];
        readonly double[] _lpc = new double[Order + 1];
        readonly double[] _tmp = new double[Order + 1];
        readonly int _bins;
        readonly float[] _envelope;
        readonly float[][][] _templates;
        readonly double[][] _cos, _sin;
        readonly float[] _distances = new float[VowelCount];

        public VowelAnalyzer()
        {
            for (int i = 0; i < FrameSize; i++)
                _window[i] = 0.54f - 0.46f * Mathf.Cos(2f * Mathf.PI * i / (FrameSize - 1));
            _bins = (int)((MaxFreq - MinFreq) / FreqStep) + 1;
            _envelope = new float[_bins];
            _cos = new double[_bins][];
            _sin = new double[_bins][];
            for (int b = 0; b < _bins; b++)
            {
                double w = 2.0 * Math.PI * (MinFreq + b * FreqStep) / TargetRate;
                _cos[b] = new double[Order + 1];
                _sin[b] = new double[Order + 1];
                for (int k = 0; k <= Order; k++)
                {
                    _cos[b][k] = Math.Cos(w * k);
                    _sin[b][k] = Math.Sin(w * k);
                }
            }
            _templates = new float[Scales.Length][][];
            for (int s = 0; s < Scales.Length; s++)
            {
                _templates[s] = new float[VowelCount][];
                for (int v = 0; v < VowelCount; v++)
                {
                    var t = new float[_bins];
                    for (int b = 0; b < _bins; b++)
                    {
                        float f = MinFreq + b * FreqStep;
                        double mag = 0;
                        for (int k = 0; k < 3; k++)
                        {
                            float fc = Formants[v, k] * Scales[s];
                            float bw = Bandwidths[k] * Scales[s];
                            double r = f / fc;
                            double d = (1 - r * r) * (1 - r * r) + (f * bw / (fc * fc)) * (f * bw / (fc * fc));
                            mag += -0.5 * Math.Log(d);
                        }
                        t[b] = (float)mag;
                    }
                    Normalize(t);
                    _templates[s][v] = t;
                }
            }
            for (int v = 0; v < VowelCount; v++) Probabilities[v] = 0.2f;
        }

        public void Reset()
        {
            Array.Clear(_ring, 0, _ring.Length);
            _ringPos = 0;
            _decimCounter = 0;
            _decimAccum = 0f;
            Level = 0f;
            Db = -120f;
            NoiseFloorDb = -60f;
            _lowpass = default;
            _inputRate = 0;
        }

        public void Push(float[] samples, int offset, int count, int sampleRate)
        {
            if (sampleRate != _inputRate)
            {
                _inputRate = sampleRate;
                _decimation = Mathf.Max(1, Mathf.RoundToInt((float)sampleRate / TargetRate));
                _lowpass = Biquad.LowPass(sampleRate, Mathf.Min(5000f, sampleRate * 0.4f / _decimation), 0.707f);
            }
            for (int i = 0; i < count; i++)
            {
                float x = _lowpass.Process(samples[offset + i] * Gain);
                _decimAccum += x;
                if (++_decimCounter >= _decimation)
                {
                    _ring[_ringPos] = _decimAccum / _decimation;
                    _ringPos = (_ringPos + 1) % _ring.Length;
                    _decimCounter = 0;
                    _decimAccum = 0f;
                }
            }
        }

        public void Analyze(float dt)
        {
            int start = (_ringPos - FrameSize + _ring.Length) % _ring.Length;
            double energy = 0;
            float prev = _ring[(start - 1 + _ring.Length) % _ring.Length];
            for (int i = 0; i < FrameSize; i++)
            {
                float x = _ring[(start + i) % _ring.Length];
                energy += x * x;
                _frame[i] = (x - 0.97f * prev) * _window[i];
                prev = x;
            }
            float rms = (float)Math.Sqrt(energy / FrameSize);
            Db = 20f * Mathf.Log10(rms + 1e-7f);

            if (Db < NoiseFloorDb) NoiseFloorDb = Mathf.Lerp(NoiseFloorDb, Db, Mathf.Clamp01(dt * 8f));
            else NoiseFloorDb += Mathf.Min(Db - NoiseFloorDb, dt * 1.5f);
            NoiseFloorDb = Mathf.Clamp(NoiseFloorDb, -90f, -25f);

            float gateDb = Mathf.Lerp(4f, 20f, NoiseGate);
            float targetLevel = Mathf.Clamp01((Db - NoiseFloorDb - gateDb) / 24f);
            if (Db < -70f) targetLevel = 0f;
            Level = targetLevel > Level ? Mathf.Lerp(Level, targetLevel, Mathf.Clamp01(dt * 30f)) : Mathf.Lerp(Level, targetLevel, Mathf.Clamp01(dt * 12f));

            if (targetLevel <= 0.02f || !ComputeEnvelope()) return;

            float centre = FormantScale;
            float best = float.MaxValue;
            for (int v = 0; v < VowelCount; v++) _distances[v] = float.MaxValue;
            for (int s = 0; s < Scales.Length; s++)
            {
                if (Mathf.Abs(Scales[s] - centre) > 0.161f) continue;
                for (int v = 0; v < VowelCount; v++)
                {
                    var t = _templates[s][v];
                    float d = 0f;
                    for (int b = 0; b < _bins; b++)
                    {
                        float diff = _envelope[b] - t[b];
                        d += diff * diff;
                    }
                    d /= _bins;
                    if (d < _distances[v]) _distances[v] = d;
                    if (d < best)
                    {
                        best = d;
                        BestScale = Scales[s];
                    }
                }
            }

            float sum = 0f;
            Span<float> p = stackalloc float[VowelCount];
            for (int v = 0; v < VowelCount; v++)
            {
                p[v] = Mathf.Exp(-(_distances[v] - best) / 0.06f);
                sum += p[v];
            }
            float rate = Mathf.Clamp01(dt * 25f) * Mathf.Clamp01(targetLevel * 3f);
            for (int v = 0; v < VowelCount; v++)
                Probabilities[v] = Mathf.Lerp(Probabilities[v], p[v] / sum, rate);
        }

        bool ComputeEnvelope()
        {
            for (int k = 0; k <= Order; k++)
            {
                double s = 0;
                for (int i = k; i < FrameSize; i++) s += _frame[i] * _frame[i - k];
                _autocorr[k] = s;
            }
            if (_autocorr[0] <= 1e-10) return false;
            _autocorr[0] *= 1.0001;

            Array.Clear(_lpc, 0, _lpc.Length);
            _lpc[0] = 1;
            double err = _autocorr[0];
            for (int i = 1; i <= Order; i++)
            {
                double acc = _autocorr[i];
                for (int j = 1; j < i; j++) acc += _lpc[j] * _autocorr[i - j];
                double k = -acc / err;
                Array.Copy(_lpc, _tmp, Order + 1);
                for (int j = 1; j < i; j++) _lpc[j] = _tmp[j] + k * _tmp[i - j];
                _lpc[i] = k;
                err *= 1 - k * k;
                if (err <= 0) return false;
            }

            for (int b = 0; b < _bins; b++)
            {
                double re = 0, im = 0;
                var c = _cos[b];
                var s = _sin[b];
                for (int k = 0; k <= Order; k++)
                {
                    re += _lpc[k] * c[k];
                    im -= _lpc[k] * s[k];
                }
                _envelope[b] = (float)(-0.5 * Math.Log(re * re + im * im + 1e-12));
            }
            Normalize(_envelope);
            return true;
        }

        // Removes level and linear tilt, then scales to unit variance.
        static void Normalize(float[] x)
        {
            int n = x.Length;
            double mx = (n - 1) * 0.5, sxx = 0, sxy = 0, my = 0;
            for (int i = 0; i < n; i++) my += x[i];
            my /= n;
            for (int i = 0; i < n; i++)
            {
                sxx += (i - mx) * (i - mx);
                sxy += (i - mx) * (x[i] - my);
            }
            double slope = sxy / sxx;
            double var = 0;
            for (int i = 0; i < n; i++)
            {
                x[i] = (float)(x[i] - my - slope * (i - mx));
                var += x[i] * x[i];
            }
            float inv = (float)(1.0 / Math.Sqrt(var / n + 1e-9));
            for (int i = 0; i < n; i++) x[i] *= inv;
        }

        struct Biquad
        {
            float _b0, _b1, _b2, _a1, _a2, _z1, _z2;

            public static Biquad LowPass(float rate, float cutoff, float q)
            {
                float w = 2f * Mathf.PI * cutoff / rate;
                float alpha = Mathf.Sin(w) / (2f * q);
                float cos = Mathf.Cos(w);
                float a0 = 1f + alpha;
                return new Biquad
                {
                    _b0 = (1f - cos) * 0.5f / a0,
                    _b1 = (1f - cos) / a0,
                    _b2 = (1f - cos) * 0.5f / a0,
                    _a1 = -2f * cos / a0,
                    _a2 = (1f - alpha) / a0,
                };
            }

            public float Process(float x)
            {
                if (_b0 == 0f && _b1 == 0f) return x;
                float y = _b0 * x + _z1;
                _z1 = _b1 * x - _a1 * y + _z2;
                _z2 = _b2 * x - _a2 * y;
                return y;
            }
        }
    }
}
