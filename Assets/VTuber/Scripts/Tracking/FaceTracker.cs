using System;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Video;

namespace VTuber.Tracking
{
    public enum FaceSourceKind { None, Camera, Video }

    public sealed class FaceTracker : MonoBehaviour
    {
        const int AnalysisWidth = 640;

        public FaceSourceKind SourceKind { get; private set; }
        public string SourceName { get; private set; } = "";
        public string Status { get; private set; } = "";
        public float TrackingFps { get; private set; }
        public float ProcessMs { get; private set; }
        public Texture SourceTexture => SourceKind == FaceSourceKind.Camera ? _webcam : (Texture)_videoTexture;
        public VideoPlayer Video => _video;
        public bool VideoFinished { get; private set; }
        public bool VideoFollowsGameTime { get; set; }
        public bool Synchronous { get; set; }

        WebCamTexture _webcam;
        VideoPlayer _video;
        RenderTexture _videoTexture;
        RenderTexture _analysis;
        long _lastVideoFrame = -1;

        Thread _worker;
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        volatile bool _running;
        volatile bool _busy;
        byte[] _pixels;
        int _pixelWidth, _pixelHeight;
        double _pixelTime;
        int _pendingWidth, _pendingHeight;
        double _pendingTime;
        Action<AsyncGPUReadbackRequest> _onReadback;
        FaceObservation _workObservation;

        readonly object _lock = new object();
        readonly float[] _workOutput = new float[NativeFace.HeaderSize + NativeFace.RegionCount * NativeFace.RegionStride];
        readonly float[] _landmarks = new float[NativeFace.HeaderSize + NativeFace.RegionCount * NativeFace.RegionStride];
        FaceObservation _latest;
        int _sequence;
        int _landmarkWidth, _landmarkHeight;

        int _fpsCount;
        float _fpsTimer;
        bool _nativeOk = true;

        void OnEnable()
        {
            _running = true;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "FaceTracker" };
            _worker.Start();
        }

        void OnDisable()
        {
            _running = false;
            _signal.Set();
            _worker?.Join(500);
            _worker = null;
            StopSource();
        }

        void OnDestroy()
        {
            if (_analysis != null) _analysis.Release();
            _signal.Dispose();
        }

        public void StartCamera(string deviceName, int width, int height, int fps)
        {
            StopSource();
            var devices = WebCamTexture.devices;
            if (devices.Length == 0)
            {
                Status = "カメラが見つかりません";
                return;
            }
            string chosen = devices[0].name;
            foreach (var d in devices)
                if (d.name == deviceName) chosen = d.name;
            _webcam = new WebCamTexture(chosen, width, height, fps);
            _webcam.Play();
            SourceKind = FaceSourceKind.Camera;
            SourceName = chosen;
            Status = _webcam.isPlaying ? "" : "カメラを開始できません（カメラの許可を確認してください）";
        }

        public void StartVideo(string path, bool loop)
        {
            StopSource();
            _video = gameObject.AddComponent<VideoPlayer>();
            _video.playOnAwake = false;
            _video.source = VideoSource.Url;
            _video.url = new Uri(System.IO.Path.GetFullPath(path)).AbsoluteUri;
            _video.isLooping = loop;
            _video.audioOutputMode = VideoAudioOutputMode.None;
            _video.renderMode = VideoRenderMode.RenderTexture;
            _video.skipOnDrop = true;
            if (VideoFollowsGameTime) _video.timeReference = VideoTimeReference.ExternalTime;
            _video.prepareCompleted += OnVideoPrepared;
            _video.loopPointReached += _ => VideoFinished = !loop;
            _video.errorReceived += (_, msg) => Status = "動画エラー: " + msg;
            _video.Prepare();
            SourceKind = FaceSourceKind.Video;
            SourceName = System.IO.Path.GetFileName(path);
            VideoFinished = false;
            Status = "";
        }

        void OnVideoPrepared(VideoPlayer vp)
        {
            int w = (int)vp.width, h = (int)vp.height;
            if (_videoTexture == null || _videoTexture.width != w || _videoTexture.height != h)
            {
                if (_videoTexture != null) _videoTexture.Release();
                _videoTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "VideoSource" };
            }
            vp.targetTexture = _videoTexture;
            vp.Play();
        }

        public void StopSource()
        {
            if (_webcam != null)
            {
                _webcam.Stop();
                Destroy(_webcam);
                _webcam = null;
            }
            if (_video != null)
            {
                _video.Stop();
                Destroy(_video);
                _video = null;
            }
            if (_videoTexture != null)
            {
                _videoTexture.Release();
                Destroy(_videoTexture);
                _videoTexture = null;
            }
            _lastVideoFrame = -1;
            SourceKind = FaceSourceKind.None;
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
                width = _landmarkWidth;
                height = _landmarkHeight;
            }
        }

        void Update()
        {
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 1f)
            {
                TrackingFps = _fpsCount / _fpsTimer;
                _fpsCount = 0;
                _fpsTimer = 0f;
            }

            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.isPlaying && Status.StartsWith("カメラを開始"))
                Status = "";

            if (_video != null && VideoFollowsGameTime && _video.isPlaying)
                _video.externalReferenceTime += Time.deltaTime;

            if (_busy || !_nativeOk) return;
            Texture source = null;
            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.didUpdateThisFrame && _webcam.width > 16)
                source = _webcam;
            else if (SourceKind == FaceSourceKind.Video && _video != null && _video.isPrepared && _videoTexture != null && _video.frame != _lastVideoFrame && _video.frame >= 0)
            {
                _lastVideoFrame = _video.frame;
                source = _videoTexture;
            }
            if (source == null) return;

            int w = AnalysisWidth;
            int h = Mathf.Max(16, Mathf.RoundToInt(AnalysisWidth * (float)source.height / source.width));
            if (_analysis == null || _analysis.width != w || _analysis.height != h)
            {
                if (_analysis != null) _analysis.Release();
                _analysis = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "FaceAnalysis" };
            }
            if (SourceKind == FaceSourceKind.Camera && _webcam.videoVerticallyMirrored)
                Graphics.Blit(source, _analysis, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else
                Graphics.Blit(source, _analysis);

            _busy = true;
            _pendingWidth = w;
            _pendingHeight = h;
            _pendingTime = Time.unscaledTimeAsDouble;
            if (Synchronous)
            {
                var request = AsyncGPUReadback.Request(_analysis, 0, TextureFormat.RGBA32);
                request.WaitForCompletion();
                if (CopyReadback(request)) Process();
                _busy = false;
            }
            else
            {
                _onReadback ??= OnReadback;
                AsyncGPUReadback.Request(_analysis, 0, TextureFormat.RGBA32, _onReadback);
            }
        }

        void OnReadback(AsyncGPUReadbackRequest request)
        {
            if (!_running || !CopyReadback(request))
            {
                _busy = false;
                return;
            }
            _signal.Set();
        }

        bool CopyReadback(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) return false;
            NativeArray<byte> data = request.GetData<byte>();
            if (_pixels == null || _pixels.Length != data.Length) _pixels = new byte[data.Length];
            data.CopyTo(_pixels);
            _pixelWidth = _pendingWidth;
            _pixelHeight = _pendingHeight;
            _pixelTime = _pendingTime;
            return true;
        }

        void WorkerLoop()
        {
            while (_running)
            {
                _signal.WaitOne();
                if (!_running) break;
                if (!_busy || _pixels == null) continue;
                Process();
                _busy = false;
            }
        }

        unsafe void Process()
        {
            try
            {
                fixed (byte* p = _pixels)
                fixed (float* o = _workOutput)
                    NativeFace.VT_Process(p, _pixelWidth, _pixelHeight, 1, o, _workOutput.Length);
                FaceObservation.Extract(_workOutput, _pixelWidth, _pixelHeight, ref _workObservation);
                _workObservation.Time = _pixelTime;
                lock (_lock)
                {
                    _latest = _workObservation;
                    _sequence++;
                    Array.Copy(_workOutput, _landmarks, _workOutput.Length);
                    _landmarkWidth = _pixelWidth;
                    _landmarkHeight = _pixelHeight;
                }
                ProcessMs = _workOutput[9];
                Interlocked.Increment(ref _fpsCount);
            }
            catch (Exception e)
            {
                _nativeOk = false;
                Status = "顔認識を初期化できません: " + e.Message;
            }
        }
    }
}
