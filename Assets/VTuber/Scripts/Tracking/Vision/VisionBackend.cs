#if UNITY_EDITOR_OSX || (UNITY_STANDALONE_OSX && !UNITY_EDITOR)
using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace VTuber.Tracking
{
    // Apple Vision through the native plugin: reads each picture back from the GPU and hands it to the worker threads of
    // the face pass and of the body pass.
    public sealed class VisionBackend : ITrackingBackend
    {
        // Vision gets the camera picture scaled to this width: enough for a face at a normal distance, and the scaling
        // averages away part of the sensor noise. A small (distant) face gets a wider picture, up to the camera's width.
        const int NormalWidth = 640;
        const int MaxWidth = 1280;
        const float MinEyeDistance = 40f;
        // The first call of Vision after a while can take most of a minute; a verification run must not go on without it.
        public const int VerificationWaitMs = 120000;

        public TrackingBackendKind Kind => TrackingBackendKind.Vision;
        public int PictureWidth => _width;
        public bool CanAccept => _ok && _running && !_readbackInFlight && !_face.Backlogged;
        public string Status { get; private set; } = "";

        FaceResults _results;
        VisionBody _body;
        readonly FrameWorker _face = new FrameWorker("FaceTracker");
        readonly float[] _output = new float[FaceLayout.BufferSize];
        FaceObservation _observation;
        volatile int _width = NormalWidth;
        int _smallFaceFrames, _largeFaceFrames;
        volatile bool _running;
        volatile bool _reset = true;
        volatile bool _ok = true;
        bool _readbackInFlight;
        int _requestWidth, _requestHeight;
        double _requestTime;
        Action<AsyncGPUReadbackRequest> _onReadback;

        public void Start(FaceResults face, BodyTracker body)
        {
            _results = face;
            _body = new VisionBody(body);
            _running = true;
            _face.Start(ProcessFace, System.Threading.ThreadPriority.Normal);
            _body.Start();
        }

        public void Stop(int timeoutMs)
        {
            if (!_running) return;
            _running = false;
            _face.RequestStop();
            _body.Stop(timeoutMs);
            _face.Stop(timeoutMs);
        }

        public void Reset()
        {
            _reset = true;
            _width = NormalWidth;
            _smallFaceFrames = _largeFaceFrames = 0;
            _face.Discard();
            _body.Reset();
        }

        public void Update() { }

        public void Submit(RenderTexture picture, double time, bool synchronous)
        {
            _requestWidth = picture.width;
            _requestHeight = picture.height;
            _requestTime = time;
            _body.Synchronous = synchronous;
            if (synchronous)
            {
                var request = AsyncGPUReadback.Request(picture, 0, TextureFormat.RGBA32);
                request.WaitForCompletion();
                // Vision must not run on the main thread (it can wait on work that needs the main thread), so the worker
                // processes the frame while this thread waits for it with a bound.
                if (Store(request))
                {
                    _face.Signal();
                    _face.Wait(VerificationWaitMs);
                    _body.WaitSynchronous();
                }
            }
            else
            {
                _readbackInFlight = true;
                _onReadback ??= OnReadback;
                AsyncGPUReadback.Request(picture, 0, TextureFormat.RGBA32, _onReadback);
            }
        }

        void OnReadback(AsyncGPUReadbackRequest request)
        {
            _readbackInFlight = false;
            if (_running && Store(request)) _face.Signal();
        }

        bool Store(AsyncGPUReadbackRequest request)
        {
            if (request.hasError) return false;
            NativeArray<byte> data = request.GetData<byte>();
            _face.Store(data, _requestWidth, _requestHeight, _requestTime);
            // The body pass works on the same picture.
            _body.Submit(data, _requestWidth, _requestHeight, _requestTime);
            return true;
        }

        unsafe void ProcessFace(byte[] pixels, int width, int height, double time)
        {
            try
            {
                if (_reset)
                {
                    _reset = false;
                    NativeFace.VT_ResetTracking();
                    NativeFace.VT_SetOption((int)FaceOption.Enhance, TrackingTuning.Enhance ? 1f : 0f);
                    NativeFace.VT_SetOption((int)FaceOption.DenoiseFrom, TrackingTuning.Enhance ? 2.8f : 0f);
                    _results.Window.ResetHistory();
                }
                fixed (byte* p = pixels)
                fixed (float* o = _output)
                    NativeFace.VT_Process(p, width, height, 1, o, _output.Length);
                FaceObservation.Extract(_output, width, height, ref _observation);
                _observation.Time = time;
                _observation.LandmarkJitter = _results.Window.Add(_output, in _observation);
                AdaptWidth(in _observation);
                _results.Publish(in _observation, _output, width, height);
            }
            catch (Exception e)
            {
                _ok = false;
                Status = "顔認識を初期化できません: " + e.Message;
            }
        }

        // A face far from the camera covers few pixels and its landmarks get unreliable: give Vision a wider picture then.
        void AdaptWidth(in FaceObservation o)
        {
            if (!o.Found || !TrackingTuning.AdaptiveResolution) return;
            // Only a face that stays small for half a second counts; single bad detections must not change the width.
            float eye = o.EyeDistancePixels;
            _smallFaceFrames = eye < MinEyeDistance ? _smallFaceFrames + 1 : 0;
            _largeFaceFrames = eye > MinEyeDistance * 2.2f ? _largeFaceFrames + 1 : 0;
            if (_smallFaceFrames >= 15 && _width < MaxWidth)
            {
                _width = Mathf.Min(MaxWidth, Mathf.CeilToInt(_width * MinEyeDistance * 1.25f / Mathf.Max(eye, 8f) / 32f) * 32);
                _smallFaceFrames = 0;
            }
            else if (_largeFaceFrames >= 15 && _width > NormalWidth)
            {
                _width = Mathf.Max(NormalWidth, Mathf.CeilToInt(_width * MinEyeDistance * 1.6f / eye / 32f) * 32);
                _largeFaceFrames = 0;
            }
        }
    }
}
#endif
