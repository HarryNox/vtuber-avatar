using UnityEngine;

namespace VTuber.Tracking
{
    public sealed class OneEuroFilter
    {
        public float MinCutoff;
        public float Beta;
        public float DerivativeCutoff;

        float _value;
        float _derivative;
        bool _initialized;

        public OneEuroFilter(float minCutoff, float beta, float derivativeCutoff = 1f)
        {
            MinCutoff = minCutoff;
            Beta = beta;
            DerivativeCutoff = derivativeCutoff;
        }

        public float Value => _value;
        public bool Initialized => _initialized;

        public void Reset(float value)
        {
            _value = value;
            _derivative = 0f;
            _initialized = true;
        }

        public float Filter(float x, float dt)
        {
            if (!_initialized || dt <= 0f)
            {
                if (!_initialized) Reset(x);
                return _value;
            }
            float dx = (x - _value) / dt;
            _derivative = Mathf.Lerp(_derivative, dx, Alpha(DerivativeCutoff, dt));
            float cutoff = MinCutoff + Beta * Mathf.Abs(_derivative);
            _value = Mathf.Lerp(_value, x, Alpha(cutoff, dt));
            return _value;
        }

        static float Alpha(float cutoff, float dt)
        {
            float tau = 1f / (2f * Mathf.PI * Mathf.Max(cutoff, 1e-4f));
            return 1f / (1f + tau / dt);
        }
    }
}
