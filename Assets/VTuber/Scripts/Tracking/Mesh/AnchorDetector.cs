using System.Collections.Generic;
using UnityEngine;

namespace VTuber.Tracking
{
    public struct Detection
    {
        public float Score;
        // In the 0-1 coordinates of the model input, y down.
        public float X, Y, Width, Height;
        public Vector2[] Points;
    }

    // Reads the output of MediaPipe's single-shot detectors (face, palm, pose): one box and a few key points per anchor.
    // The anchors sit at the centres of the cells of each layer's grid, two per layer.
    public sealed class AnchorDetector
    {
        const float MinOverlap = 0.3f;

        public int AnchorCount => _anchors.Count;
        public int ValuesPerAnchor => 4 + _points * 2;
        public int OutputCount => AnchorCount * (ValuesPerAnchor + 1);

        readonly List<Vector2> _anchors = new List<Vector2>();
        readonly int _points;
        readonly float _size, _minScore;
        readonly List<Detection> _candidates = new List<Detection>();
        readonly List<Detection> _cluster = new List<Detection>();

        public AnchorDetector(int size, float minScore, int points, params int[] strides)
        {
            _minScore = minScore;
            _size = size;
            _points = points;
            for (int layer = 0; layer < strides.Length;)
            {
                int stride = strides[layer], perCell = 0;
                for (; layer < strides.Length && strides[layer] == stride; layer++) perCell += 2;
                int cells = (size + stride - 1) / stride;
                for (int y = 0; y < cells; y++)
                    for (int x = 0; x < cells; x++)
                        for (int n = 0; n < perCell; n++) _anchors.Add(new Vector2((x + 0.5f) / cells, (y + 0.5f) / cells));
            }
        }

        // raw: all boxes and points, then all scores (logits). Overlapping boxes are averaged by their scores.
        public void Decode(float[] raw, List<Detection> result)
        {
            result.Clear();
            _candidates.Clear();
            int scores = AnchorCount * ValuesPerAnchor;
            for (int i = 0; i < AnchorCount; i++)
            {
                float score = 1f / (1f + Mathf.Exp(-Mathf.Clamp(raw[scores + i], -100f, 100f)));
                if (!(score >= _minScore)) continue;
                int b = i * ValuesPerAnchor;
                var a = _anchors[i];
                var d = new Detection
                {
                    Score = score, Width = raw[b + 2] / _size, Height = raw[b + 3] / _size, Points = new Vector2[_points],
                    X = a.x + raw[b] / _size, Y = a.y + raw[b + 1] / _size,
                };
                for (int p = 0; p < _points; p++) d.Points[p] = new Vector2(a.x + raw[b + 4 + p * 2] / _size, a.y + raw[b + 5 + p * 2] / _size);
                _candidates.Add(d);
            }
            _candidates.Sort((p, q) => q.Score.CompareTo(p.Score));
            while (_candidates.Count > 0)
            {
                var best = _candidates[0];
                _cluster.Clear();
                for (int i = _candidates.Count - 1; i >= 0; i--)
                    if (i == 0 || Overlap(best, _candidates[i]) > MinOverlap)
                    {
                        _cluster.Add(_candidates[i]);
                        _candidates.RemoveAt(i);
                    }
                result.Add(Average(best.Score));
            }
        }

        Detection Average(float score)
        {
            var d = new Detection { Score = score, Points = new Vector2[_points] };
            float total = 0f;
            foreach (var c in _cluster)
            {
                total += c.Score;
                d.X += c.X * c.Score;
                d.Y += c.Y * c.Score;
                d.Width += c.Width * c.Score;
                d.Height += c.Height * c.Score;
                for (int p = 0; p < _points; p++) d.Points[p] += c.Points[p] * c.Score;
            }
            d.X /= total;
            d.Y /= total;
            d.Width /= total;
            d.Height /= total;
            for (int p = 0; p < _points; p++) d.Points[p] /= total;
            return d;
        }

        static float Overlap(in Detection a, in Detection b)
        {
            float x = Mathf.Min(a.X + a.Width * 0.5f, b.X + b.Width * 0.5f) - Mathf.Max(a.X - a.Width * 0.5f, b.X - b.Width * 0.5f);
            float y = Mathf.Min(a.Y + a.Height * 0.5f, b.Y + b.Height * 0.5f) - Mathf.Max(a.Y - a.Height * 0.5f, b.Y - b.Height * 0.5f);
            if (x <= 0f || y <= 0f) return 0f;
            return x * y / (a.Width * a.Height + b.Width * b.Height - x * y);
        }
    }
}
