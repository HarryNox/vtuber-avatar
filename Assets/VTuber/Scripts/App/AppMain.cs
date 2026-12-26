using System;
using System.Threading.Tasks;
using UnityEngine;
using VTuber.Audio;
using VTuber.Avatar;
using VTuber.Output;
using VTuber.Tracking;

namespace VTuber.App
{
    public sealed class AppMain : MonoBehaviour
    {
        [SerializeField] Shader _compositeShader = default;
        [SerializeField] Shader _previewShader = default;
        // Syphon or Spout resources; the build sets the one for its platform (SenderResources in the editor scripts).
        [SerializeField] UnityEngine.Object _senderResources = default;

        public AppSettings Settings { get; private set; }
        public FaceTracker Tracker { get; private set; }
        public FaceSolver Solver { get; } = new FaceSolver();
        public BodySolver BodySolver { get; } = new BodySolver();
        public LipSync LipSync { get; private set; }
        public AvatarHost Avatar { get; private set; }
        public OutputRenderer Output { get; private set; }
        public Shader PreviewShader => _previewShader;
        public AvatarPose Pose { get; private set; }
        public string Notice { get; private set; } = "";
        public float RenderFps { get; private set; }
        public bool TestMode { get; private set; }
        public string SettingsPath { get; private set; }

        int _observationSequence = -1;
        int _bodySequence = -1, _body3DSequence = -1;
        readonly BodyObservation _bodyObservation = new BodyObservation();
        readonly Body3DObservation _body3DObservation = new Body3DObservation();
        float _saveTimer = -1f;
        float _stableTracking;
        float _noticeTimer;
        float _fpsTimer;
        int _fpsFrames;
        bool _picking;
        bool _brokenArguments;

        void Awake()
        {
            try { Platform.PrepareWorkingDirectory(); }
            catch (Exception e) { Debug.LogWarning("Could not change the working directory: " + e.Message); }
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.ForceEnable;
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-vtNoActivity") < 0)
                try { Platform.KeepFullSpeedInBackground(); }
                catch (Exception e) { Debug.LogWarning("The app may slow down in the background: " + e.Message); }
            var args = Environment.GetCommandLineArgs();
            int settingsArg = Array.IndexOf(args, "-vtSettings");
            if (settingsArg >= 0 && settingsArg + 1 < args.Length) SettingsPath = args[settingsArg + 1];
            TestMode = Array.IndexOf(args, "-vtTest") >= 0;
            if (!TestMode && HasBrokenTestArguments(args))
            {
                _brokenArguments = true;
                Debug.LogError("[VTuber] The arguments for the verification mode could not be read, so the app quits without opening the camera or the microphone.");
                Application.Quit(3);
                enabled = false;
                return;
            }
            Settings = AppSettings.Load(SettingsPath);
            QualitySettings.vSyncCount = 0;
            Application.runInBackground = true;

            Tracker = new GameObject("Face Tracker").AddComponent<FaceTracker>();
            Tracker.transform.SetParent(transform, false);
            LipSync = new GameObject("Lip Sync").AddComponent<LipSync>();
            LipSync.transform.SetParent(transform, false);
            Avatar = new GameObject("Avatar").AddComponent<AvatarHost>();
            Output = new GameObject("Output").AddComponent<OutputRenderer>();
            Output.Initialize(Avatar, _compositeShader, _senderResources);
            Avatar.Loaded += () =>
            {
                Settings.vrmPath = Avatar.LoadedPath;
                MarkDirty();
                ShowNotice("読み込みました: " + Avatar.Title);
            };
            gameObject.AddComponent<SettingsUI>();
            if (TestMode) gameObject.AddComponent<TestRunner>();
        }

        static bool HasBrokenTestArguments(string[] args)
        {
            for (int i = 1; i < args.Length; i++)
                if (args[i].Contains("-vtTest") || args[i].Contains(" -vt")) return true;
            return false;
        }

        void Start()
        {
            if (_brokenArguments) return;
            ApplySettings();
            UseTrackingBackend(Settings.trackingBackend);
            Debug.Log($"[VTuber] started: tracking {Tracker.BackendKind}, {SystemInfo.graphicsDeviceType} on {SystemInfo.graphicsDeviceName}, {SystemInfo.operatingSystem}");
            if (TestMode) return;

            try { Platform.RequestCameraAndMicrophone(); }
            catch (Exception e) { Debug.LogWarning(e.Message); }
            Tracker.StartCamera(Settings.cameraDevice, Settings.cameraWidth, Settings.cameraHeight, Settings.cameraFps);
            if (Settings.lipSyncMode != LipSyncMode.CameraOnly) LipSync.StartMicrophone(Settings.micDevice);
            if (!string.IsNullOrEmpty(Settings.vrmPath)) _ = LoadAvatar(Settings.vrmPath);
        }

        public void UseTrackingBackend(TrackingBackendKind wanted)
        {
            Settings.trackingBackend = wanted;
            Tracker.UseBackend(wanted);
            Settings.UseCalibrationOf(Tracker.BackendKind);
            Solver.ResetAdaptation(Settings.calibration);
            BodySolver.ResetReference(Settings.calibration);
            MarkDirty();
        }

        public void ApplySettings()
        {
            Application.targetFrameRate = Mathf.Clamp(Settings.targetFps, 30, 144);
            Output.Apply(Settings);
            MarkDirty();
        }

        public async Task<bool> LoadAvatar(string path)
        {
            ShowNotice("読み込み中…");
            bool ok = await Avatar.LoadAsync(path);
            if (ok) Debug.Log("[VTuber] avatar loaded: " + Avatar.Title);
            if (!ok && !string.IsNullOrEmpty(Avatar.Error)) ShowNotice(Avatar.Error, Avatar.FileAccessDenied ? 20f : 6f);
            return ok;
        }

        public async void PickAvatar()
        {
            if (_picking) return;
            _picking = true;
            string path = null;
            try { path = await Platform.PickFile("VRMファイルを選択してください", "vrm"); }
            catch (Exception e) { ShowNotice("ファイル選択を開けません: " + e.Message, 5f); }
            finally { _picking = false; }
            if (!string.IsNullOrEmpty(path)) _ = LoadAvatar(path);
        }

        public void Calibrate() => Calibrate(false);

        void Calibrate(bool automatic)
        {
            if (!Solver.Tracking)
            {
                ShowNotice("顔が見つかりません。カメラに正面を向けてからもう一度お試しください", 4f);
                return;
            }
            if (!automatic) ShowNotice("キャリブレーション中… 正面を向いて自然な表情でいてください", 1.5f);
            // The neutral upper body (shoulder width, height and tilt) is taken over the same moment as the face.
            BodySolver.StartCalibration(null);
            Solver.StartCalibration(c =>
            {
                if (c != null) BodySolver.FinishCalibration(c);
                else BodySolver.FinishCalibration(new Calibration());
                if (c == null)
                {
                    ShowNotice("キャリブレーションに失敗しました（顔が安定して映っていません）", 4f);
                    return;
                }
                Settings.calibration = c;
                MarkDirty();
                ShowNotice(automatic ? "正面を自動で登録しました（カメラの位置を変えたら C キーで登録し直せます）" : "キャリブレーションしました", automatic ? 5f : 3f);
            });
        }

        public void RestartCamera() => Tracker.StartCamera(Settings.cameraDevice, Settings.cameraWidth, Settings.cameraHeight, Settings.cameraFps);

        public void RestartMicrophone()
        {
            if (Settings.lipSyncMode == LipSyncMode.CameraOnly) LipSync.StopInput();
            else LipSync.StartMicrophone(Settings.micDevice);
        }

        public void MarkDirty() => _saveTimer = 1f;

        public void ShowNotice(string message, float seconds = 3f)
        {
            Notice = message;
            _noticeTimer = seconds;
        }

        void Update()
        {
            float dt = Time.deltaTime;
            if (Avatar.WaitingForFileAccess)
                ShowNotice(Platform.FileAccessWait, 0.5f);
            _fpsTimer += Time.unscaledDeltaTime;
            _fpsFrames++;
            if (_fpsTimer >= 1f)
            {
                RenderFps = _fpsFrames / _fpsTimer;
                _fpsFrames = 0;
                _fpsTimer = 0f;
            }
            if (_noticeTimer > 0f && (_noticeTimer -= Time.unscaledDeltaTime) <= 0f) Notice = "";
            if (_saveTimer > 0f && (_saveTimer -= Time.unscaledDeltaTime) <= 0f && !TestMode) Settings.Save(SettingsPath);

            if (Tracker.TryGetLatest(ref _observationSequence, out var observation))
                Solver.Observe(observation, Settings, dt);
            var pose = Solver.Update(Settings, dt, Time.time);
            UpdateBody(pose, dt);
            LipSync.Mix(Settings, Solver.CameraMouthOpen, Solver.CameraMouthWide, dt);
            pose.Aa = LipSync.Aa;
            pose.Ih = LipSync.Ih;
            pose.Ou = LipSync.Ou;
            pose.Ee = LipSync.Ee;
            pose.Oh = LipSync.Oh;
            Pose = pose;

            if (!Settings.calibration.valid && Solver.Tracking && !Solver.Calibrating)
            {
                _stableTracking += dt;
                if (_stableTracking > 2f)
                {
                    _stableTracking = float.MinValue;
                    Calibrate(true);
                }
            }
            else if (!Solver.Tracking && _stableTracking > 0f)
            {
                _stableTracking = 0f;
            }

            if (!TestMode) HandleHotkeys();
        }

        void UpdateBody(in AvatarPose pose, float dt)
        {
            var body = Tracker.Body;
            bool any = Settings.upperBodyEnabled || Settings.armsEnabled || Settings.fingersEnabled;
            body.BodyEnabled = any;
            body.HandsEnabled = Settings.armsEnabled || Settings.fingersEnabled;
            body.Depth3DEnabled = TrackingTuning.BodyDepth3D && (Settings.armsEnabled || Settings.upperBodyEnabled);
            if (body.TryGetLatest(ref _bodySequence, _bodyObservation))
                BodySolver.Observe(_bodyObservation, Settings, pose.HeadPitch);
            if (body.TryGetLatest3D(ref _body3DSequence, _body3DObservation))
                BodySolver.Observe3D(_body3DObservation, Settings);
            double now = Tracker.Synchronous ? Time.timeAsDouble : Time.unscaledTimeAsDouble;
            BodySolver.Update(Settings, dt, now);
        }

        void LateUpdate()
        {
            Output.UpdateFraming(Settings);
            Avatar.Apply(Pose, BodySolver.Pose, Settings, Time.time, Time.deltaTime);
            Output.Render();
        }

        void HandleHotkeys()
        {
            if (GUIUtility.keyboardControl != 0) return;
            if (Input.GetKeyDown(KeyCode.C)) Calibrate();
            if (Input.GetKeyDown(KeyCode.Alpha1)) Avatar.Emotion = Emotion.Neutral;
            if (Input.GetKeyDown(KeyCode.Alpha2)) Avatar.Emotion = Emotion.Happy;
            if (Input.GetKeyDown(KeyCode.Alpha3)) Avatar.Emotion = Emotion.Angry;
            if (Input.GetKeyDown(KeyCode.Alpha4)) Avatar.Emotion = Emotion.Sad;
            if (Input.GetKeyDown(KeyCode.Alpha5)) Avatar.Emotion = Emotion.Relaxed;
            if (Input.GetKeyDown(KeyCode.Alpha6)) Avatar.Emotion = Emotion.Surprised;
        }

        void OnApplicationQuit()
        {
            if (!TestMode && !_brokenArguments) Settings.Save(SettingsPath);
        }
    }
}
