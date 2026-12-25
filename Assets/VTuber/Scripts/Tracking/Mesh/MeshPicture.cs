using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VTuber.Tracking
{
    // The camera picture on the GPU, with smaller copies for clean down-scaling, and the brightness and noise of the face in it.
    public sealed class MeshPicture : IDisposable
    {
        // Brightness (0-255) that dark faces are raised to, and the noise from which the picture is smoothed.
        const float BrightnessTarget = 110f;
        const float SmoothFrom = 2.8f;
        const int MeasureGroups = 8;
        const int MeasureWidth = 640;

        public int Width { get; private set; }
        public int Height { get; private set; }
        public float Brightness { get; private set; } = -1f;
        public float Noise { get; private set; } = -1f;
        // Brightening for what was measured last, and the one that suited the face.
        public float Gain { get; private set; } = 1f;
        public float FaceGain { get; private set; } = 1f;
        public bool Smoothed { get; private set; }

        public readonly ComputeShader Shader;
        readonly int _crop, _measure;
        readonly ComputeBuffer _sums = new ComputeBuffer(3, sizeof(uint));
        readonly uint[] _zero = new uint[3];
        readonly uint[] _counts = new uint[3];
        readonly Action<AsyncGPUReadbackRequest> _onMeasured;
        RenderTexture _texture;
        bool _measuring, _measuringFace, _measuredFace, _disposed;
        float _gain = 1f;

        static readonly int PictureId = UnityEngine.Shader.PropertyToID("_Picture"), InputId = UnityEngine.Shader.PropertyToID("_Input"),
            SizeId = UnityEngine.Shader.PropertyToID("_Size"), RowUId = UnityEngine.Shader.PropertyToID("_RowU"), RowVId = UnityEngine.Shader.PropertyToID("_RowV"),
            LodId = UnityEngine.Shader.PropertyToID("_Lod"), ScaleId = UnityEngine.Shader.PropertyToID("_Scale"), BiasId = UnityEngine.Shader.PropertyToID("_Bias"),
            GainId = UnityEngine.Shader.PropertyToID("_Gain"), SoftenId = UnityEngine.Shader.PropertyToID("_Soften"), ZeroId = UnityEngine.Shader.PropertyToID("_ZeroOutside"),
            SumsId = UnityEngine.Shader.PropertyToID("_Sums"), BoxId = UnityEngine.Shader.PropertyToID("_Box"), DecodedId = UnityEngine.Shader.PropertyToID("_Decoded"), MipId = UnityEngine.Shader.PropertyToID("_Mip");

        public MeshPicture(ComputeShader shader)
        {
            Shader = shader;
            _crop = shader.FindKernel("Crop");
            _measure = shader.FindKernel("Measure");
            _onMeasured = OnMeasured;
        }

        public void Set(RenderTexture picture)
        {
            if (_texture == null || picture.width != Width || picture.height != Height)
            {
                if (_texture != null) _texture.Release();
                Width = picture.width;
                Height = picture.height;
                _texture = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGB32) { name = "TrackingPicture", useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear };
                _texture.Create();
            }
            Graphics.Blit(picture, _texture);
            _texture.GenerateMips();
            Shader.SetInt(DecodedId, _texture.sRGB && QualitySettings.activeColorSpace == ColorSpace.Linear ? 1 : 0);
        }

        public void Crop(ComputeBuffer input, int size, in Region region, float scale, float bias, bool zeroOutside, bool faceGain)
        {
            float cos = Mathf.Cos(region.Angle), sin = Mathf.Sin(region.Angle);
            float px = region.Width / size, py = region.Height / size;
            // Input pixel (column, row) -> picture pixel (y down) -> uv (v up).
            float x0 = region.Center.x - 0.5f * (region.Width * cos - region.Height * sin);
            float y0 = region.Center.y - 0.5f * (region.Width * sin + region.Height * cos);
            Shader.SetVector(RowUId, new Vector4(px * cos / Width, -py * sin / Width, x0 / Width));
            Shader.SetVector(RowVId, new Vector4(-px * sin / Height, -py * cos / Height, 1f - y0 / Height));
            Shader.SetFloat(LodId, Mathf.Max(0f, Mathf.Log(Mathf.Max(px, py), 2f)));
            Shader.SetInt(SizeId, size);
            Shader.SetFloat(ScaleId, scale);
            Shader.SetFloat(BiasId, bias);
            Shader.SetFloat(GainId, faceGain ? FaceGain : Gain);
            float soften = Smoothed ? 0.5f * Mathf.Max(1f, Width / (float)MeasureWidth) : 0f;
            Shader.SetVector(SoftenId, new Vector4(soften / Width, soften / Height));
            Shader.SetInt(ZeroId, zeroOutside ? 1 : 0);
            Shader.SetTexture(_crop, PictureId, _texture);
            Shader.SetBuffer(_crop, InputId, input);
            Shader.Dispatch(_crop, (size + 7) / 8, (size + 7) / 8, 1);
        }

        // Measures the middle of the region (mostly skin); the result arrives some frames later unless synchronous.
        public void Measure(in Region region, bool isFace, bool synchronous)
        {
            if (_measuring) return;
            _measuringFace = isFace;
            int mip = Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(Width / (float)MeasureWidth, 2f)), 0, _texture.mipmapCount - 1);
            int w = Width >> mip, h = Height >> mip;
            const int samples = MeasureGroups * 8;
            float shrink = 1f / (1 << mip);
            int bw = Mathf.RoundToInt(region.Width * shrink), bh = Mathf.RoundToInt(region.Height * shrink);
            int x0 = Mathf.Clamp(Mathf.RoundToInt(region.Center.x * shrink) - bw / 2, 1, w - 2);
            int x1 = Mathf.Clamp(x0 + bw, x0 + 1, w - 1);
            // Texture rows start at the bottom of the picture.
            int y0 = Mathf.Clamp(Mathf.RoundToInt(h - region.Center.y * shrink) - bh / 2, 1, h - 2);
            int y1 = Mathf.Clamp(y0 + bh, y0 + 1, h - 1);
            if (x1 - x0 < 8 || y1 - y0 < 8) return;
            int stepX = Mathf.Max(1, (x1 - x0) / samples), stepY = Mathf.Max(1, (y1 - y0) / samples);
            int groupsX = Mathf.Clamp((x1 - x0) / stepX / 8, 1, MeasureGroups), groupsY = Mathf.Clamp((y1 - y0) / stepY / 8, 1, MeasureGroups);
            _sums.SetData(_zero);
            Shader.SetInts(BoxId, x0, y0, stepX, stepY);
            Shader.SetInt(MipId, mip);
            Shader.SetTexture(_measure, PictureId, _texture);
            Shader.SetBuffer(_measure, SumsId, _sums);
            Shader.Dispatch(_measure, groupsX, groupsY, 1);
            _measuring = true;
            if (synchronous)
            {
                var request = AsyncGPUReadback.Request(_sums);
                request.WaitForCompletion();
                OnMeasured(request);
            }
            else AsyncGPUReadback.Request(_sums, _onMeasured);
        }

        void OnMeasured(AsyncGPUReadbackRequest request)
        {
            _measuring = false;
            if (_disposed || request.hasError) return;
            request.GetData<uint>().CopyTo(_counts);
            if (_counts[2] == 0) return;
            Brightness = _counts[0] / (float)_counts[2];
            bool newFace = _measuringFace && !_measuredFace;
            _measuredFace = _measuringFace;
            Noise = _counts[1] / 16f / _counts[2] * Mathf.Sqrt(Mathf.PI / 2f) / 6f;
            if (!TrackingTuning.Enhance)
            {
                Gain = FaceGain = _gain = 1f;
                Smoothed = false;
                return;
            }
            // The same rules as in the native plugin: brighten a dark face slowly, but not a nearly black picture.
            float want = Mathf.Clamp(BrightnessTarget / Mathf.Max(Brightness, 1f), 1f, 3f);
            want = 1f + (want - 1f) * Mathf.Clamp01((Brightness - 12f) / 13f);
            _gain += (want - _gain) * (newFace ? 1f : 0.15f);
            Gain = _gain > 1.05f ? _gain : 1f;
            // Kept while the face is lost: what surrounds a face needs another gain than the face.
            if (_measuringFace) FaceGain = Gain;
            Smoothed = Noise * Gain >= SmoothFrom;
        }

        // The face was found with the brightening of its surroundings.
        public void UseGainForFace() => FaceGain = Gain;

        public void ResetMeasurement()
        {
            Gain = FaceGain = _gain = 1f;
            _measuredFace = false;
            Smoothed = false;
            Brightness = Noise = -1f;
        }

        public void Dispose()
        {
            _disposed = true;
            _sums.Dispose();
            if (_texture != null) _texture.Release();
            _texture = null;
        }
    }
}
