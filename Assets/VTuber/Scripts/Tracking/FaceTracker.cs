using System;
using System.Collections;
using UnityEngine;
using UnityEngine.Video;

namespace VTuber.Tracking
{
    public enum FaceSourceKind { None, Camera, Video, ImageSequence }

    // Delivers the pictures of the camera (or of a test video) to the tracking backend and exposes its results.
    public sealed class FaceTracker : MonoBehaviour
    {
        const int MinPictureWidth = 640;

        public FaceSourceKind SourceKind { get; private set; }
        public string SourceName { get; private set; } = "";
        public string Status => _status.Length > 0 || _backend == null ? _status : _backend.Status;
        public float TrackingFps { get; private set; }
        public float ProcessMs => _results.ProcessMs;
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
        public TrackingBackendKind BackendKind => _backend != null ? _backend.Kind : TrackingBackends.Resolve(_wantedBackend);

        WebCamTexture _webcam;
        VideoPlayer _video;
        RenderTexture _videoTexture;
        RenderTexture _analysis;
        long _lastVideoFrame = -1;
        string[] _images;
        int _imageIndex;
        Texture2D _imageTexture;

        readonly FaceResults _results = new FaceResults();
        ITrackingBackend _backend;
        TrackingBackendKind _wantedBackend;
        string _status = "", _loggedStatus = "";
        bool _newFrame;

        float _fpsTimer;
        int _cameraFrames;
        float _cameraSilence;
        int _cameraPictures;
        // What the settings ask for (the running camera may have fallen back to another size).
        bool _cameraWanted;
        string _wantedCamera;
        int _wantedWidth, _wantedHeight, _wantedFps;
        float _statsTimer, _statsLogTimer;
        float _cameraStartTime;
        bool _cameraRetried;
        int _cameraRequestWidth, _cameraRequestHeight, _cameraRequestFps;
        string _cameraRequestName;
        bool _videoReleasedForQuit;

        void OnEnable()
        {
            Application.wantsToQuit += ReleaseVideoBeforeQuit;
        }

        // Chooses what analyses the pictures. Can be called at any time; the picture source keeps running.
        public void UseBackend(TrackingBackendKind wanted)
        {
            _wantedBackend = wanted;
            if (_backend != null && _backend.Kind != TrackingBackends.Resolve(wanted)) StopBackend(1000);
            EnsureBackend();
        }

        void EnsureBackend()
        {
            if (_backend != null || _videoReleasedForQuit) return;
            _backend = TrackingBackends.Create(TrackingBackends.Resolve(_wantedBackend));
            _backend?.Start(_results, Body);
        }

        void StopBackend(int timeoutMs)
        {
            _backend?.Stop(timeoutMs);
            _backend = null;
            _results.Clear();
            Body.Clear();
        }

        // A VideoPlayer still alive when the engine shuts down can hang the quit forever, so release it a few frames earlier.
        bool ReleaseVideoBeforeQuit()
        {
            if (_videoReleasedForQuit) return true;
            _videoReleasedForQuit = true;
            // Requests still running on worker threads while the engine shuts down can hang the quit: let them finish now,
            // while everything is still alive.
            StopBackend(3000);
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
            StopBackend(500);
            StopSource();
        }

        void OnDestroy()
        {
            if (_analysis != null) _analysis.Release();
        }

        public void StartCamera(string deviceName, int width, int height, int fps)
        {
            StopSource();
            _cameraRetried = false;
            _cameraWanted = true;
            _wantedCamera = deviceName;
            _wantedWidth = width;
            _wantedHeight = height;
            _wantedFps = fps;
            _cameraSilence = 0f;
            _cameraPictures = 0;
            var devices = WebCamTexture.devices;
            if (devices.Length == 0)
            {
                _status = "カメラが見つかりません";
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
            _status = _webcam.isPlaying ? "" : "カメラを開始できません（カメラの許可を確認してください）";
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
            _video.errorReceived += (_, msg) => _status = "動画エラー: " + msg;
            _video.Prepare();
            SourceKind = FaceSourceKind.Video;
            SourceName = System.IO.Path.GetFileName(path);
            VideoFinished = false;
            _status = "";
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
            _status = "";
        }

        public void StopSource()
        {
            _cameraWanted = false;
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
            _backend?.Reset();
            _results.Clear();
            Body.Clear();
            _newFrame = false;
            SourceKind = FaceSourceKind.None;
        }

        public bool TryGetLatest(ref int lastSequence, out FaceObservation observation) => _results.TryGetLatest(ref lastSequence, out observation);

        public void CopyLandmarks(float[] destination, out int width, out int height) => _results.CopyLandmarks(destination, out width, out height);

        void Update()
        {
            if (_videoReleasedForQuit) return;
            _fpsTimer += Time.unscaledDeltaTime;
            if (_fpsTimer >= 1f)
            {
                TrackingFps = _results.TakeFrameCount() / _fpsTimer;
                _fpsTimer = 0f;
            }

            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.isPlaying && _status.StartsWith("カメラを開始"))
                _status = "";
            UpdateCameraHealth();
            if (Status != _loggedStatus) Debug.Log("[VTuber] tracking status: " + (Status.Length > 0 ? Status : "ok"));
            _loggedStatus = Status;
            UpdateStats();
            Body.Update(Time.unscaledDeltaTime);

            if (_video != null && VideoFollowsGameTime && _video.isPlaying)
                _video.externalReferenceTime += Time.deltaTime;

            EnsureBackend();
            if (_backend == null) return;
            _backend.Update();
            if (SourceKind == FaceSourceKind.Camera && _webcam != null && _webcam.didUpdateThisFrame && _webcam.width > 16)
            {
                _newFrame = true;
                _cameraFrames++;
                _cameraPictures++;
                _cameraSilence = 0f;
            }
            else if (SourceKind == FaceSourceKind.Video && _video != null && _video.isPrepared && _videoTexture != null && _video.frame >= 0 && _video.frame != _lastVideoFrame)
            {
                _lastVideoFrame = _video.frame;
                _newFrame = true;
            }
            else if (SourceKind == FaceSourceKind.ImageSequence && _imageIndex < _images.Length)
                _newFrame = true;

            if (!_newFrame || !_backend.CanAccept) return;

            Texture source = SourceTexture;
            if (SourceKind == FaceSourceKind.ImageSequence)
            {
                _imageTexture.LoadImage(System.IO.File.ReadAllBytes(_images[_imageIndex++]));
                VideoFinished = _imageIndex >= _images.Length;
            }
            if (source == null) return;
            _newFrame = false;

            int w = Mathf.Min(_backend.PictureWidth, Mathf.Max(MinPictureWidth, source.width));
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

            _backend.Submit(_analysis, Synchronous ? Time.timeAsDouble : Time.unscaledTimeAsDouble, Synchronous);
        }

        const string CameraSilent = "カメラの映像が来ません（ほかのアプリがカメラを使っていないか、カメラの許可を確認してください）";

        void UpdateCameraHealth()
        {
            if (!_cameraWanted) return;
            // No pictures: the camera is used by another app, was unplugged or is not allowed. Say so and open it again from
            // time to time, so that it comes back by itself. (Short steps, or waking up from sleep would count as silence.)
            _cameraSilence += Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            if (_cameraSilence > 16f)
            {
                StartCamera(_wantedCamera, _wantedWidth, _wantedHeight, _wantedFps);
                if (_webcam != null) _status = CameraSilent;
                return;
            }
            if (SourceKind != FaceSourceKind.Camera || _webcam == null) return;
            if (_cameraSilence > 6f) _status = CameraSilent;
            // Opening a camera that is in use can still deliver a single empty picture.
            else if (_status == CameraSilent && _cameraPictures > 10) _status = "";
            // A camera that cannot deliver the requested size sometimes does not start at all: fall back to 640x480 once.
            if (!_cameraRetried && _webcam.width <= 16 && Time.unscaledTime - _cameraStartTime > 4f && _cameraRequestWidth > 640)
            {
                _cameraRetried = true;
                string name = _cameraRequestName;
                int fps = _cameraRequestFps;
                StopSource();
                _cameraRetried = true;
                _cameraWanted = true;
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
            Stats = _results.Window.Summarize();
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
            return $"tracking (last {t.Seconds:0}s, {t.Frames} frames): lost {t.LostRatio * 100f:0.0}%, landmark jitter {(float.IsNaN(t.Jitter) ? "-" : t.Jitter.ToString("0.00") + "%")} of eye distance, " +
                   $"face brightness {t.Brightness:0} gain {t.Gain:0.00} noise {t.Noise:0.0} smoothed {t.SmoothedRatio * 100f:0}%, quality {t.Quality:0.00}, " +
                   $"analysis {(_analysis != null ? _analysis.width : 0)}px, camera {CameraWidth}x{CameraHeight} {CameraFps:0.0}fps, {BackendKind} {ProcessMs:0.0}ms";
        }

        public string DebugState => $"results={_results.Sequence} canAccept={_backend != null && _backend.CanAccept} image={_imageIndex}";
    }
}
