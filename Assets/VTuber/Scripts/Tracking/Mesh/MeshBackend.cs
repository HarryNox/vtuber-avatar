using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace VTuber.Tracking
{
    // MediaPipe's face, pose and hand models on the GPU (Unity Sentis, compute shaders). Runs on every platform with
    // compute shaders; nothing here depends on the operating system.
    //
    // The face goes first and is analysed for every picture. The body and the hands follow as a second job of their own,
    // which skips pictures while the previous one is still being worked on. Each model looks at the place where it found
    // its part in the previous picture; a detector searches the whole picture only while there is nothing to follow.
    // The main thread only issues GPU commands and reads small result buffers when they have arrived.
    public sealed class MeshBackend : ITrackingBackend
    {
        const int MaxFaceJobs = 2;
        const double PalmInterval = 0.066;
        const double DepthInterval = 0.2;
        // A body pass that takes longer than this is followed by a pause.
        const float RelaxedBodyMs = 50f;
        const float SlowBodyMs = 60f;
        // Hands of the same person can touch; two results this close to each other are the same hand.
        const float SameHand = 0.6f;

        public static bool Supported => SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback;
        // Verification: raw landmarks are appended to this file.
        public static string DumpPath;
        // The larger body model hardly ever invents joints that are out of sight; the smaller one takes a third of the time.
        const string LargePoseModel = "pose_landmarks_heavy", SmallPoseModel = "pose_landmarks_full";
        // Verification: a fixed body model instead of the choice by speed.
        public static string PoseModelName;

        public TrackingBackendKind Kind => TrackingBackendKind.Mesh;
        public int PictureWidth => 1280;
        public bool CanAccept => _running && _freeFaceJobs.Count > 0;
        public string Status { get; private set; } = "";

        // A model run whose result is on its way back from the GPU.
        sealed class Job
        {
            public MeshModel Model;
            public Region Region;
            public int Width, Height;
            public double Time;
            public float Started;
            public int Slot;
            public int Generation;
            public float[] Result = Array.Empty<float>();
            public Action<AsyncGPUReadbackRequest> OnDone;
            public Action<Job> Finish;
            public Action<Job> Read;
        }

        FaceResults _face;
        BodyTracker _body;
        MeshPicture _picture;
        bool _running;
        int _generation;

        MeshModel _faceModel, _faceDetector, _poseModel, _poseDetector, _handModel, _palmDetector;
        AnchorDetector _faceAnchors, _poseAnchors, _palmAnchors;
        int _refine;
        readonly List<Detection> _detections = new List<Detection>();

        readonly Stack<Job> _freeFaceJobs = new Stack<Job>();
        readonly Vector3[] _points = new Vector3[MeshFace.PointCount];
        readonly EyeClosing _eyeA = new EyeClosing(), _eyeB = new EyeClosing();
        readonly float[] _buffer = new float[FaceLayout.BufferSize];
        FaceObservation _observation;
        Region _faceRegion, _lastFace;
        // Found: the detector's find, not yet confirmed by the landmark model.
        bool _faceFollowed, _faceFound, _hadFace;
        // The part of the picture to search next, and how often all parts were searched. Rounds take turns between the
        // brightening that suited the lost face and the one for the middle of the picture.
        int _faceSearch, _faceRound;

        readonly Job _poseJob = new Job(), _palmJob = new Job();
        readonly Job[] _handJobs = { new Job { Slot = 0 }, new Job { Slot = 1 } };
        readonly MeshHand[] _hands = { new MeshHand(), new MeshHand() };
        readonly MeshBody _pose = new MeshBody();
        readonly BodyObservation _bodyWork = new BodyObservation();
        readonly Body3DObservation _depthWork = new Body3DObservation();
        Region _bodyRegion;
        bool _bodyFollowed, _poseFound;
        int _bodyPending;
        float _bodyRest;
        string _poseModelName;
        int _slowPasses;
        int _palmSearch, _squareSearch;
        Action<Job> _readPose, _findPose;
        double _lastPalm = -1, _lastDepth = -1;

        public void Start(FaceResults face, BodyTracker body)
        {
            _face = face;
            _body = body;
            if (!Supported)
            {
                Status = "この PC の GPU では認識を動かせません（コンピュートシェーダーが必要です）";
                return;
            }
            try
            {
                var shader = Resources.Load<ComputeShader>("Tracking/MeshTracking");
                _refine = shader.FindKernel("RefinePose");
                _picture = new MeshPicture(shader);
                _faceModel = MeshFace.CreateModel();
                _faceDetector = MeshFace.CreateDetectorModel();
                _faceAnchors = MeshFace.CreateDetector();
                _poseModelName = PoseModelName ?? LargePoseModel;
                _poseModel = MeshBody.CreateModel(_poseModelName);
                _poseDetector = MeshBody.CreateDetectorModel();
                _poseAnchors = MeshBody.CreateDetector();
                _handModel = MeshHand.CreateModel();
                _palmDetector = MeshHand.CreateDetectorModel();
                _palmAnchors = MeshHand.CreateDetector();
            }
            catch (Exception e)
            {
                Status = "認識を初期化できません: " + e.Message;
                Debug.LogException(e);
                Release();
                return;
            }
            for (int i = 0; i < MaxFaceJobs; i++) _freeFaceJobs.Push(Prepare(new Job()));
            _readPose = ReadPose;
            _findPose = FindPose;
            _palmJob.Read = FindHands;
            Prepare(_poseJob);
            Prepare(_palmJob);
            foreach (var job in _handJobs) Prepare(job).Read = ReadHand;
            _running = true;
            Reset();
        }

        Job Prepare(Job job)
        {
            job.OnDone = request => Receive(job, request);
            return job;
        }

        public void Stop(int timeoutMs)
        {
            if (!_running) return;
            _running = false;
            _generation++;
            // The buffers must not go away while the GPU still copies from them.
            AsyncGPUReadback.WaitAllRequests();
            Release();
        }

        void Release()
        {
            foreach (var model in new[] { _faceModel, _faceDetector, _poseModel, _poseDetector, _handModel, _palmDetector }) model?.Dispose();
            _faceModel = _faceDetector = _poseModel = _poseDetector = _handModel = _palmDetector = null;
            _picture?.Dispose();
            _picture = null;
        }

        public void Reset()
        {
            _generation++;
            _faceFollowed = _faceFound = _hadFace = false;
            _faceSearch = _faceRound = 0;
            _eyeA.Reset();
            _eyeB.Reset();
            _bodyFollowed = _poseFound = false;
            foreach (var hand in _hands) hand.Active = false;
            _lastPalm = _lastDepth = -1;
            _picture?.ResetMeasurement();
            _face.Window.ResetHistory();
        }

        public void Update() { }

        public void Submit(RenderTexture picture, double time, bool synchronous)
        {
            _picture.Set(picture);
            MeasureFace(synchronous);
            if (synchronous)
            {
                var job = _freeFaceJobs.Pop();
                // Follow, or search and then follow; a face lost in this picture is searched again at once.
                for (int step = 0; step < 10 && !StartFace(job, time, true); step++) { }
                _freeFaceJobs.Push(job);
                if (_body.Active) RunBodySynchronously(time);
                return;
            }
            StartFace(_freeFaceJobs.Pop(), time, false);
            if (_body.Active && _bodyPending == 0 && Time.realtimeSinceStartup >= _bodyRest) StartBody(time);
        }

        void Run(Job job, MeshModel model, in Region region, double time, Action<Job> finish, bool faceGain = false)
        {
            job.Model = model;
            job.Region = region;
            job.Width = _picture.Width;
            job.Height = _picture.Height;
            job.Time = time;
            job.Started = Time.realtimeSinceStartup;
            job.Generation = _generation;
            job.Finish = finish;
            if (job.Result.Length != model.OutputCount) job.Result = new float[model.OutputCount];
            model.Run(_picture, region, faceGain);
        }

        void Await(Job job) => AsyncGPUReadback.Request(job.Model.Output, job.Model.OutputCount * sizeof(float), 0, job.OnDone);

        static void Fetch(Job job)
        {
            var request = AsyncGPUReadback.Request(job.Model.Output, job.Model.OutputCount * sizeof(float), 0);
            request.WaitForCompletion();
            if (request.hasError) Array.Clear(job.Result, 0, job.Result.Length);
            else request.GetData<float>().CopyTo(job.Result);
        }

        void Receive(Job job, AsyncGPUReadbackRequest request)
        {
            if (!_running) return;
            if (request.hasError) Array.Clear(job.Result, 0, job.Result.Length);
            else request.GetData<float>().CopyTo(job.Result);
            job.Finish(job);
        }

        static float Elapsed(Job job) => (Time.realtimeSinceStartup - job.Started) * 1000f;

        // ---- Face ----

        // Returns true when the picture is done (always, unless synchronous).
        bool StartFace(Job job, double time, bool synchronous)
        {
            bool lastGain = _faceRound % 2 == 0;
            if (_faceFollowed) Run(job, _faceModel, _faceRegion, time, FinishFace, !_faceFound || lastGain);
            else Run(job, _faceDetector, SearchRegion(), time, FinishFaceSearch, lastGain);
            if (!synchronous)
            {
                Await(job);
                return true;
            }
            Fetch(job);
            if (_faceFollowed)
            {
                bool found = _faceFound;
                if (ReadFace(job)) return true;
                if (!found) return false;
            }
            else if (FindFace(job)) return false;
            // Whole picture first, then the squares of its height.
            if (_faceSearch != 0) return false;
            PublishNoFace(job);
            return true;
        }

        void FinishFace(Job job)
        {
            _freeFaceJobs.Push(job);
            if (job.Generation != _generation) return;
            if (!ReadFace(job)) PublishNoFace(job);
        }

        void FinishFaceSearch(Job job)
        {
            _freeFaceJobs.Push(job);
            if (job.Generation != _generation || _faceFollowed) return;
            if (!FindFace(job)) PublishNoFace(job);
        }

        // The detector sees the whole picture first; a small face far away only shows up in the squares cut out of it.
        Region SearchRegion()
        {
            int w = _picture.Width, h = _picture.Height;
            float side = Mathf.Min(w, h);
            if (_faceSearch == 0 || w == h) return Region.Whole(w, h);
            float t = _faceSearch == 1 ? 0.5f : _faceSearch == 2 ? 0f : 1f;
            return new Region(new Vector2(Mathf.Lerp(side * 0.5f, w - side * 0.5f, t), Mathf.Lerp(side * 0.5f, h - side * 0.5f, t)), side, side, 0f);
        }

        bool FindFace(Job job)
        {
            _faceAnchors.Decode(job.Result, _detections);
            float bestScore = 0f;
            foreach (var d in _detections)
            {
                var region = MeshFace.RegionOf(d, job.Region);
                // Prefer the face of the previous pictures over a larger face that just appeared, then the largest one.
                float score = (d.Score >= MeshFace.ClearFind ? 1000f : 1f) * region.Width * region.Width * (_hadFace ? 1f + 4f * Region.Overlap(region, _lastFace) : 1f);
                if (score <= bestScore) continue;
                bestScore = score;
                _faceRegion = region;
            }
            _faceFollowed = _faceFound = bestScore > 0f;
            if (!_faceFollowed) SearchFaceElsewhere();
            return _faceFollowed;
        }

        void SearchFaceElsewhere()
        {
            _faceSearch = (_faceSearch + 1) % 4;
            if (_faceSearch == 0) _faceRound++;
        }

        bool ReadFace(Job job)
        {
            float presence = MeshFace.Read(job.Result, job.Region, job.Model.Size, job.Height, _points);
            if (!(presence >= MeshFace.MinPresence))
            {
                // A find that turns out not to be a face must not be found again: go on with the next part of the picture.
                if (_faceFound) SearchFaceElsewhere();
                _faceFollowed = _faceFound = false;
                return false;
            }
            if (_faceFound && _faceRound % 2 == 1) _picture.UseGainForFace();
            _faceFound = false;
            _faceSearch = _faceRound = 0;
            _faceRegion = _lastFace = MeshFace.Follow(_points, job.Height);
            _hadFace = true;
            Array.Clear(_buffer, 0, _buffer.Length);
            FillMeasurements(job);
            _observation = new FaceObservation { Time = job.Time };
            MeshFace.Observe(_points, job.Result, presence, job.Width, job.Height, _buffer, _eyeA, _eyeB, ref _observation);
            PublishFace(job);
            return true;
        }

        void PublishNoFace(Job job)
        {
            Array.Clear(_buffer, 0, _buffer.Length);
            FillMeasurements(job);
            FaceObservation.Extract(_buffer, job.Width, job.Height, ref _observation);
            PublishFace(job);
        }

        void FillMeasurements(Job job)
        {
            _buffer[FaceHeader.ProcessMs] = Elapsed(job);
            _buffer[FaceHeader.Brightness] = _picture.Brightness;
            _buffer[FaceHeader.Gain] = _picture.Gain;
            _buffer[FaceHeader.Noise] = _picture.Noise;
            _buffer[FaceHeader.Smoothed] = _picture.Smoothed ? 1f : 0f;
        }

        void PublishFace(Job job)
        {
            _observation.Time = job.Time;
            _observation.LandmarkJitter = _face.Window.Add(_buffer, in _observation);
            _face.Publish(in _observation, _buffer, job.Width, job.Height);
            if (DumpPath != null) Dump(0, job);
        }

        // Without a confirmed face, the middle of the picture stands in for it.
        void MeasureFace(bool synchronous)
        {
            bool face = _faceFollowed && !_faceFound;
            var region = face
                ? new Region(_lastFace.Center, _lastFace.Width * 0.4f, _lastFace.Height * 0.4f, 0f)
                : new Region(new Vector2(_picture.Width * 0.5f, _picture.Height * 0.5f), _picture.Width * 0.3f, _picture.Height * 0.36f, 0f);
            _picture.Measure(region, face, synchronous);
        }

        // ---- Body and hands ----

        void StartBody(double time)
        {
            _bodyPending = 0;
            if (_body.BodyEnabled || _body.HandsEnabled)
            {
                StartPose(time);
                Queue(_poseJob);
            }
            if (_body.HandsEnabled)
            {
                for (int i = 0; i < 2; i++)
                    if (_hands[i].Active)
                    {
                        Run(_handJobs[i], _handModel, _hands[i].Region, time, FinishBodyPart);
                        Queue(_handJobs[i]);
                    }
                if ((!_hands[0].Active || !_hands[1].Active) && (time - _lastPalm >= PalmInterval || time < _lastPalm))
                {
                    _lastPalm = time;
                    Run(_palmJob, _palmDetector, NextPalmSearch(), time, FinishBodyPart);
                    Queue(_palmJob);
                }
            }
            else foreach (var hand in _hands) hand.Active = false;
        }

        void Queue(Job job)
        {
            _bodyPending++;
            Await(job);
        }

        void StartPose(double time)
        {
            if (!_bodyFollowed)
            {
                _poseJob.Read = _findPose;
                Run(_poseJob, _poseDetector, Region.Whole(_picture.Width, _picture.Height), time, FinishBodyPart);
                return;
            }
            _poseJob.Read = _readPose;
            Run(_poseJob, _poseModel, _bodyRegion, time, FinishBodyPart);
            var shader = _picture.Shader;
            shader.SetInt("_Size", _poseModel.Size);
            shader.SetBuffer(_refine, "_Landmarks", _poseModel.Output);
            shader.SetBuffer(_refine, "_Heatmap", _poseModel.Extra);
            shader.Dispatch(_refine, 1, 1, 1);
        }

        void FinishBodyPart(Job job)
        {
            _bodyPending--;
            if (job.Generation != _generation) return;
            job.Read(job);
            if (_bodyPending > 0) return;
            // On a slow GPU, leave room between two passes for the face and the avatar.
            _bodyRest = Time.realtimeSinceStartup + Mathf.Min(0.2f, Mathf.Max(0f, Elapsed(_poseJob) - RelaxedBodyMs) * 0.001f);
            PublishBody(_poseJob);
            UseSmallModelIfSlow();
        }

        // Results arrive a few pictures after the request, so the time of a pass includes about three pictures of waiting.
        void UseSmallModelIfSlow()
        {
            if (_poseModelName != LargePoseModel || PoseModelName != null) return;
            bool slow = Elapsed(_poseJob) > SlowBodyMs + 3000f * Mathf.Min(Time.smoothDeltaTime, 0.05f);
            _slowPasses = slow ? _slowPasses + 1 : Mathf.Max(0, _slowPasses - 2);
            if (_slowPasses < 40) return;
            Debug.Log($"[VTuber] body model: {Elapsed(_poseJob):0} ms is too slow for this GPU, using the smaller one");
            _poseModelName = SmallPoseModel;
            _poseModel.Dispose();
            _poseModel = MeshBody.CreateModel(_poseModelName);
        }

        void ReadPose(Job job)
        {
            float presence = _pose.Read(job.Result, job.Region, job.Model.Size, job.Height, out var next);
            _poseFound = _bodyFollowed = presence >= MeshBody.MinPresence;
            if (_bodyFollowed) _bodyRegion = next;
            if (DumpPath != null) Dump(1, job);
        }

        void FindPose(Job job)
        {
            _poseFound = false;
            _poseAnchors.Decode(job.Result, _detections);
            float best = 0f;
            foreach (var d in _detections)
            {
                var region = MeshBody.RegionOf(d, job.Region);
                if (region.Width * d.Score <= best) continue;
                best = region.Width * d.Score;
                _bodyRegion = region;
            }
            _bodyFollowed = best > 0f;
        }

        void ReadHand(Job job)
        {
            _hands[job.Slot].Read(job.Result, job.Region, job.Model.Size);
            if (DumpPath != null) Dump(2, job);
        }

        // Where to search for a hand next. Hands are small in the whole picture, so the searches take turns between the
        // surroundings of a wrist that the body model sees, the three squares along the picture and the whole picture.
        Region NextPalmSearch()
        {
            _palmSearch++;
            if (_poseFound && _palmSearch % 2 == 0)
            {
                float shoulders = _pose.ShoulderWidth;
                for (int i = 0; i < 2; i++)
                {
                    bool left = (_palmSearch / 2 + i) % 2 == 0;
                    if (!_pose.HandArea(left, _picture.Height, out var center) || shoulders < 20f) continue;
                    bool followed = false;
                    foreach (var hand in _hands) followed |= hand.Active && Vector2.Distance(hand.Region.Center, center) < 0.35f * shoulders;
                    if (!followed) return new Region(center, 1.6f * shoulders, 1.6f * shoulders, 0f);
                }
            }
            int w = _picture.Width, h = _picture.Height, side = Mathf.Min(w, h), step = _squareSearch++ % 4;
            if (step == 3) return Region.Whole(w, h);
            float along = side * 0.5f + step * 0.5f * (Mathf.Max(w, h) - side);
            return new Region(w > h ? new Vector2(along, h * 0.5f) : new Vector2(w * 0.5f, along), side, side, 0f);
        }

        void FindHands(Job job)
        {
            _palmAnchors.Decode(job.Result, _detections);
            foreach (var d in _detections)
            {
                var region = MeshHand.RegionOf(d, job.Region);
                bool known = false;
                foreach (var hand in _hands) known |= hand.Active && Region.Overlap(hand.Region, region) > SameHand;
                if (known) continue;
                foreach (var hand in _hands)
                {
                    if (hand.Active) continue;
                    hand.Begin(region);
                    break;
                }
            }
        }

        // Two slots that ended up on the same hand: keep the better one.
        void SeparateHands()
        {
            MeshHand a = _hands[0], b = _hands[1];
            if (!a.Active || !b.Active || a.RightScore < 0f || b.RightScore < 0f || Region.Overlap(a.Region, b.Region) < SameHand) return;
            float distance = 0f;
            for (int i = 0; i < HandPoint.Count; i++) distance += Vector2.Distance(a.Points[i], b.Points[i]);
            if (distance / HandPoint.Count > 0.15f * a.Region.Width) return;
            (a.Presence >= b.Presence ? b : a).Active = false;
        }

        void PublishBody(Job job)
        {
            SeparateHands();
            var o = _bodyWork;
            o.Time = job.Time;
            o.Width = job.Width;
            o.Height = job.Height;
            o.ProcessMs = Elapsed(job);
            o.Found = false;
            if (_poseFound) _pose.Observe(o);
            else Array.Clear(o.Joints, 0, o.Joints.Length);
            o.HandCount = 0;
            for (int i = 0; i < 2; i++)
            {
                // A hand that was only just found has no points yet.
                bool ready = _hands[i].Active && _hands[i].RightScore >= 0f;
                if (ready) _hands[i].Observe(o.Hands[i], job.Height);
                else o.Hands[i].Valid = false;
                if (ready) o.HandCount++;
            }
            _body.Publish(o);

            if (!_body.Depth3DEnabled || (job.Time - _lastDepth < DepthInterval && job.Time >= _lastDepth)) return;
            _lastDepth = job.Time;
            _depthWork.Found = false;
            if (_poseFound) _pose.Observe3D(_depthWork);
            _depthWork.Time = job.Time;
            _depthWork.ProcessMs = o.ProcessMs;
            _body.Publish3D(_depthWork);
        }

        void RunBodySynchronously(double time)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool searching = !_bodyFollowed;
                StartPose(time);
                Fetch(_poseJob);
                if (!searching)
                {
                    ReadPose(_poseJob);
                    if (_poseFound) break;
                }
                else
                {
                    FindPose(_poseJob);
                    if (!_bodyFollowed) break;
                    StartPose(time);
                    Fetch(_poseJob);
                    ReadPose(_poseJob);
                    break;
                }
            }
            if (_body.HandsEnabled)
            {
                for (int i = 0; i < 2; i++) ReadHandSynchronously(i, time);
                if (!_hands[0].Active || !_hands[1].Active)
                {
                    bool first = _hands[0].Active, second = _hands[1].Active;
                    Run(_palmJob, _palmDetector, NextPalmSearch(), time, FinishBodyPart);
                    Fetch(_palmJob);
                    FindHands(_palmJob);
                    if (!first) ReadHandSynchronously(0, time);
                    if (!second) ReadHandSynchronously(1, time);
                }
            }
            else foreach (var hand in _hands) hand.Active = false;
            PublishBody(_poseJob);
        }

        void ReadHandSynchronously(int slot, double time)
        {
            if (!_hands[slot].Active) return;
            Run(_handJobs[slot], _handModel, _hands[slot].Region, time, FinishBodyPart);
            Fetch(_handJobs[slot]);
            ReadHand(_handJobs[slot]);
        }

        // One record: kind (0 face, 1 pose, 2 hand), slot, time, picture size, region, number of values, values.
        void Dump(int kind, Job job)
        {
            using var writer = new BinaryWriter(new FileStream(DumpPath, FileMode.Append));
            foreach (float v in new[] { kind, job.Slot, (float)job.Time, job.Width, job.Height, job.Region.Center.x, job.Region.Center.y, job.Region.Width, job.Region.Angle, job.Result.Length }) writer.Write(v);
            foreach (float v in job.Result) writer.Write(v);
        }
    }
}
