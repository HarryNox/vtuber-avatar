using System;
using System.Collections;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Video;

namespace VTuber.Tracking
{
    public enum FaceSourceKind { None, Camera, Video, ImageSequence }

    public sealed class FaceTracker : MonoBehaviour
    {
        // Vision gets the camera picture scaled to this width: enough for a face at a normal distance, and the scaling
        // averages away part of the sensor noise. A small (distant) face gets a wider picture, up to the camera's width.
        const int AnalysisWidth = 640;
        const int MaxAnalysisWidth = 1280;
        const float MinEyeDistance = 40f;

        public FaceSourceKind SourceKind { get; private set; }
        public string SourceName { get; private set; } = "";
        public string Status { get; private set; } = "";
        public float TrackingFps { get; private set; }
        public float ProcessMs { get; private set; }
        public TrackingStats Stats { get; private set; }
        public int CameraWidth => _webcam != null ? _webcam.width : 0;
        public int CameraHeight => _webcam != null ? _webcam.height : 0;
        public float CameraFps { get; private set; }
        public Texture SourceTexture => SourceKind switch
        {
            FaceSourceKind.Camera => _webcam,
            FaceSourceKind.Video => _videoTexture,
            FaceSourceKind.ImageSequence => _imageTexture,
            _ => null,
        };
        public VideoPlayer Video => _video;
        public BodyTracker Body { get; } = new BodyTracker();
        public bool VideoFinished { get; private set; }
        public bool VideoFollowsGameTime { get; set; }
        public bool Synchronous { get; set; }

        WebCamTexture _webcam;
        VideoPlayer _video;
        RenderTexture _videoTexture;
        RenderTexture _analysis;
        long _lastVideoFrame = -1;
        string[] _images;
        int _imageIndex;
        Texture2D _imageTexture;

        Thread _worker;
        readonly AutoResetEvent _signal = new AutoResetEvent(false);
        readonly ManualResetEvent _processed = new ManualResetEvent(false);
        volatile bool _running;
        volatile bool _readbackInFlight;
        volatile bool _workerBusy;
        bool _newFrame;
        readonly object _pixelLock = new object();
        byte[] _readyPixels;
        int _readyWidth, _readyHeight;
        double _readyTime;
        bool _readyValid;
        int _requestWidth, _requestHeight;
        double _requestTime;
        byte[] _pixels;
        int _pixelWidth, _pixelHeight;
        double _pixelTime;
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
        int _cameraFrames;
        float _statsTimer, _statsLogTimer;
        float _cameraStartTime;
        bool _cameraRetried;
        int _cameraRequestWidth, _cameraRequestHeight, _cameraRequestFps;
        string _cameraRequestName;
        int _analysisWidth = AnalysisWidth;
        int _smallFaceFrames, _largeFaceFrames;
        volatile bool _resetNative = true;
        readonly TrackingStatsWindow _statsWindow = new TrackingStatsWindow(900);
        bool _nativeOk = true;
        bool _videoReleasedForQuit;

        void OnEnable()
        {
            _running = true;
            _worker = new Thread(WorkerLoop) { IsBackground = true, Name = "FaceTracker" };
            _worker.Start();
            Body.Start();
            Application.wantsToQuit += ReleaseVideoBeforeQuit;
        }

        // A VideoPlayer still alive when the engine shuts down can hang the quit forever, so release it a few frames earlier.
        bool ReleaseVideoBeforeQuit()
        {
            if (_videoReleasedForQuit) return true;
            _videoReleasedForQuit = true;
            // Vision requests still running on the worker threads while the engine shuts down can hang the quit:
            // let them finish now, while everything is still alive.
            StopWorkers(3000);
            if (_video == null) return true;
            StopSource();
            StartCoroutine(QuitAfterVideoReleased());
            return false;
        }

        IEnumerator QuitAfterVideoReleased()
        {
            yield return null;
            yield return null;
            Application.Quit();
        }

        void OnDisable()
        {
            Application.wantsToQuit -= ReleaseVideoBeforeQuit;
            StopWorkers(500);
            StopSource();
        }

        void StopWorkers(int timeoutMs)
        {
            _running = false;
            _signal.Set();
            Body.Stop(timeoutMs);
            _worker?.Join(timeoutMs);
            _worker = null;
        }

        void OnDestroy()
        {
            if (_analysis != null) _analysis.Release();
            _signal.Dispose();
            _processed.Dispose();
        }

        public void StartCamera(string deviceName, int width, int height, int fps)
        {
            StopSource();
            _cameraRetried = false;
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
            _cameraRequestName = chosen;
            _cameraRequestWidth = width;
            _cameraRequestHeight = height;
            _cameraRequestFps = fps;
            _cameraStartTime = Time.unscaledTime;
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

        // Test input: a folder of numbered images, one consumed per frame.
        public void StartImageSequence(string directory)
        {
            StopSource();
            _images = System.IO.Directory.GetFiles(directory, "*.jpg");
            Array.Sort(_images, StringComparer.Ordinal);
            _imageIndex = 0;
            _imageTexture = new Texture2D(2, 2, TextureFormat.RGB24, false) { name = "ImageSequence" };
            SourceKind = FaceSourceKind.ImageSequence;
            SourceName = System.IO.Path.GetFileName(directory);
            VideoFinished = _images.Length == 0;
            Status = "";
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
                _video.targetTexture = null;
                Destroy(_video);
                _video = null;
            }
            if (_videoTexture != null)
            {
                _videoTexture.Release();
                Destroy(_videoTexture);
                _videoTexture = null;
            }
            if (_imageTexture != null)
            {
                Destroy(_imageTexture);
                _imageTexture = null;
            }
            _images = null;
            _lastVideoFrame = -1;
            _resetNative = true;
            _analysisWidth = AnalysisWidth;
            _smallFaceFrames = _largeFaceFrames = 0;
            _statsWindow.Clear();
            Body.Reset();
            _newFrame = false;
            lock (_pixelLock) _readyValid = false;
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
            if (_videoReleasedForQuit) return;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 1f)
            {
                TrackingFps = _fpsCount / _fpsTimer;
                _fpsCount = 0;
                _fpsTimer = 0f;
            }

            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.isPlaying && Status.StartsWith("カメラを開始"))
                Status = "";
            UpdateCameraHealth();
            UpdateStats();
            Body.Synchronous = Synchronous;
            Body.Update(Time.unscaledDeltaTime);

            if (_video != null && VideoFollowsGameTime && _video.isPlaying)
                _video.externalReferenceTime += Time.deltaTime;

            if (!_nativeOk) return;
            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.didUpdateThisFrame && _webcam.width > 16)
            {
                _newFrame = true;
                _cameraFrames++;
            }
            else if (SourceKind == FaceSourceKind.Video && _video != null && _video.isPrepared && _videoTexture != null && _video.frame >= 0 && _video.frame != _lastVideoFrame)
            {
                _lastVideoFrame = _video.frame;
                _newFrame = true;
            }
            else if (SourceKind == FaceSourceKind.ImageSequence && _imageIndex < _images.Length)
                _newFrame = true;

            if (!_newFrame || _readbackInFlight) return;
            if (!Synchronous && _workerBusy && _readyValid) return;

            Texture source = SourceTexture;
            if (SourceKind == FaceSourceKind.ImageSequence)
            {
                _imageTexture.LoadImage(System.IO.File.ReadAllBytes(_images[_imageIndex++]));
                VideoFinished = _imageIndex >= _images.Length;
            }
            if (source == null) return;
            _newFrame = false;

            int w = Mathf.Min(_analysisWidth, Mathf.Max(AnalysisWidth, source.width));
            int h = Mathf.Max(16, Mathf.RoundToInt(w * (float)source.height / source.width));
            if (_analysis == null || _analysis.width != w || _analysis.height != h)
            {
                if (_analysis != null) _analysis.Release();
                _analysis = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32) { name = "FaceAnalysis" };
            }
            if (SourceKind == FaceSourceKind.Camera && _webcam.videoVerticallyMirrored)
                Graphics.Blit(source, _analysis, new Vector2(1f, -1f), new Vector2(0f, 1f));
            else
                Graphics.Blit(source, _analysis);

            _requestWidth = w;
            _requestHeight = h;
            _requestTime = Synchronous ? Time.timeAsDouble : Time.unscaledTimeAsDouble;
            if (Synchronous)
            {
                var request = AsyncGPUReadback.Request(_analysis, 0, TextureFormat.RGBA32);
                request.WaitForCompletion();
                // Vision must not run on the main thread (it can wait on work that needs the main thread), so the worker
                // processes the frame while this thread waits for it with a bound.
                if (StoreReadback(request))
                {
                    _processed.Reset();
                    _signal.Set();
                    _processed.WaitOne(2000);
                    Body.WaitSynchronous();
                }
            }
            else
            {
                _readbackInFlight = true;
                _onReadback ??= OnReadback;
                AsyncGPUReadback.Request(_analysis, 0, TextureFormat.RGBA32, _onReadback);
            }
        }

        void OnReadback(AsyncGPUReadbackRequest request)
        {
            _readbackInFlight = false;
            if (_running && StoreReadback(request)) _signal.Set();
        }

        bool StoreReadback(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) return false;
            NativeArray<byte> data = request.GetData<byte>();
            lock (_pixelLock)
            {
                if (_readyPixels == null || _readyPixels.Length != data.Length) _readyPixels = new byte[data.Length];
                data.CopyTo(_readyPixels);
                _readyWidth = _requestWidth;
                _readyHeight = _requestHeight;
                _readyTime = _requestTime;
                _readyValid = true;
            }
            // The body pass works on the same picture.
            Body.Submit(data, _requestWidth, _requestHeight, _requestTime);
            return true;
        }

        bool TakeReady()
        {
            lock (_pixelLock)
            {
                if (!_readyValid) return false;
                (_pixels, _readyPixels) = (_readyPixels, _pixels);
                _pixelWidth = _readyWidth;
                _pixelHeight = _readyHeight;
                _pixelTime = _readyTime;
                _readyValid = false;
                return true;
            }
        }

        // A face far from the camera covers few pixels and its landmarks get unreliable: give Vision a wider picture then.
        void AdaptAnalysisWidth(in FaceObservation o)
        {
            if (!o.Found || !TrackingTuning.AdaptiveResolution) return;
            // Only a face that stays small for half a second counts; single bad detections must not change the width.
            float eye = o.EyeDistancePixels;
            _smallFaceFrames = eye < MinEyeDistance ? _smallFaceFrames + 1 : 0;
            _largeFaceFrames = eye > MinEyeDistance * 2.2f ? _largeFaceFrames + 1 : 0;
            if (_smallFaceFrames >= 15 && _analysisWidth < MaxAnalysisWidth)
            {
                _analysisWidth = Mathf.Min(MaxAnalysisWidth, Mathf.CeilToInt(_analysisWidth * MinEyeDistance * 1.25f / Mathf.Max(eye, 8f) / 32f) * 32);
                _smallFaceFrames = 0;
            }
            else if (_largeFaceFrames >= 15 && _analysisWidth > AnalysisWidth)
            {
                _analysisWidth = Mathf.Max(AnalysisWidth, Mathf.CeilToInt(_analysisWidth * MinEyeDistance * 1.6f / eye / 32f) * 32);
                _largeFaceFrames = 0;
            }
        }

        void UpdateCameraHealth()
        {
            if (SourceKind != FaceSourceKind.Camera || _webcam == null) return;
            // A camera that cannot deliver the requested size sometimes does not start at all: fall back to 640x480 once.
            if (!_cameraRetried && _webcam.width <= 16 && Time.unscaledTime - _cameraStartTime > 4f && _cameraRequestWidth > 640)
            {
                _cameraRetried = true;
                string name = _cameraRequestName;
                int fps = _cameraRequestFps;
                StopSource();
                _cameraRetried = true;
                _webcam = new WebCamTexture(name, 640, 480, fps);
                _webcam.Play();
                SourceKind = FaceSourceKind.Camera;
                SourceName = name;
                _cameraRequestName = name;
                _cameraRequestWidth = 640;
                _cameraRequestHeight = 480;
                _cameraRequestFps = fps;
                _cameraStartTime = Time.unscaledTime;
                Debug.Log("[VTuber] camera did not start at the requested size; retrying at 640x480");
            }
        }

        void UpdateStats()
        {
            _statsTimer += Time.unscaledDeltaTime;
            if (_statsTimer < 1f) return;
            CameraFps = _cameraFrames / _statsTimer;
            _cameraFrames = 0;
            _statsTimer = 0f;
            Stats = _statsWindow.Summarize();
            _statsLogTimer += 1f;
            if (_statsLogTimer >= 60f && Stats.Frames > 0)
            {
                _statsLogTimer = 0f;
                Debug.Log("[VTuber] " + DescribeStats());
            }
        }

        public string DescribeStats()
        {
            var t = Stats;
            return $"tracking (last {t.Seconds:0}s, {t.Frames} frames): lost {t.LostRatio * 100f:0.0}%, landmark jitter {t.Jitter:0.00}% of eye distance, " +
                   $"face brightness {t.Brightness:0} gain {t.Gain:0.00} noise {t.Noise:0.0} smoothed {t.SmoothedRatio * 100f:0}%, quality {t.Quality:0.00}, " +
                   $"analysis {_analysisWidth}px, camera {CameraWidth}x{CameraHeight} {CameraFps:0.0}fps, vision {ProcessMs:0.0}ms";
        }

        public string DebugState => $"results={_sequence} inFlight={_readbackInFlight} workerBusy={_workerBusy} ready={_readyValid} image={_imageIndex}";

        void WorkerLoop()
        {
            while (_running)
            {
                _signal.WaitOne();
                while (_running && TakeReady())
                {
                    _workerBusy = true;
                    Process();
                    _workerBusy = false;
                }
                _processed.Set();
            }
        }

        unsafe void Process()
        {
            try
            {
                if (_resetNative)
                {
                    _resetNative = false;
                    NativeFace.VT_ResetTracking();
                    TrackingTuning.ApplyNative();
                    _statsWindow.ResetHistory();
                }
                fixed (byte* p = _pixels)
                fixed (float* o = _workOutput)
                    NativeFace.VT_Process(p, _pixelWidth, _pixelHeight, 1, o, _workOutput.Length);
                FaceObservation.Extract(_workOutput, _pixelWidth, _pixelHeight, ref _workObservation);
                _workObservation.Time = _pixelTime;
                _workObservation.LandmarkJitter = _statsWindow.Add(_workOutput, in _workObservation);
                AdaptAnalysisWidth(in _workObservation);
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
