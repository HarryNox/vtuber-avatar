using System;
using System.IO;
using UnityEngine;

namespace VTuber.App
{
    public enum LipSyncMode { CameraAndMic, CameraOnly, MicOnly }
    public enum BackgroundMode { Transparent, Green, Blue, Magenta }

    [Serializable]
    public sealed class Calibration
    {
        public bool valid;
        public float yaw, pitch, roll;
        public float eyeLeft = 0.18f, eyeRight = 0.18f;
        public float browLeft = 0.26f, browRight = 0.26f;
        public float mouthOpen;
        public float mouthWidth = 0.8f;
        public float gazeX, gazeY;
        public float faceX = 0.5f, faceY = 0.5f, faceScale = 0.1f;
    }

    [Serializable]
    public sealed class AppSettings
    {
        public const int CurrentVersion = 2;
        public int version = CurrentVersion;
        public string vrmPath = "";

        public string cameraDevice = "";
        public int cameraWidth = 1280;
        public int cameraHeight = 720;
        public int cameraFps = 30;
        public bool mirror = true;

        public float headYawGain = 1f;
        public float headPitchGain = 1f;
        public float headRollGain = 1f;
        public float bodyFollow = 0.35f;
        public float bodyLean = 1f;
        public float headSmoothing = 0.5f;
        public float faceSmoothing = 0.5f;

        public bool linkEyes = true;
        public float eyeCloseEase = 0.4f;
        public float browGain = 1f;
        public bool gazeEnabled = true;
        public float gazeGain = 1f;
        public bool autoBlinkWhenLost = true;

        public LipSyncMode lipSyncMode = LipSyncMode.CameraAndMic;
        public float mouthGain = 1f;
        public string micDevice = "";
        public float micGain = 1f;
        public float noiseGate = 0.3f;
        public float formantScale = 1.1f;
        public float vowelStrength = 1f;

        public float breathing = 1f;
        public float idleMotion = 1f;
        public float armAngle = 84f;
        public float elbowBend = 28f;

        public int outputWidth = 1920;
        public int outputHeight = 1080;
        public BackgroundMode background = BackgroundMode.Transparent;
        public bool syphonEnabled = true;
        public int msaa = 8;
        public int targetFps = 60;

        public float viewFov = 22f;
        public float viewDistance = 1.8f;
        public float viewHeight = -0.03f;
        public float viewOffsetX = 0f;
        public float avatarYaw = 0f;

        public float lightIntensity = 0.9f;
        public float lightYaw = -25f;
        public float lightPitch = 30f;
        public float ambient = 0.25f;
        public float rimLight = 0.25f;

        public bool showCameraPreview = true;
        public float uiScale = 1f;

        public Calibration calibration = new Calibration();

        public static string FilePath => Path.Combine(Application.persistentDataPath, "settings.json");

        public static AppSettings Load(string path = null)
        {
            path ??= FilePath;
            try
            {
                if (File.Exists(path))
                {
                    var s = JsonUtility.FromJson<AppSettings>(File.ReadAllText(path));
                    if (s != null)
                    {
                        s.calibration ??= new Calibration();
                        s.Migrate();
                        return s;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("設定ファイルを読み込めませんでした: " + e.Message);
            }
            return new AppSettings();
        }

        void Migrate()
        {
            // Version 2: 640x480 gives Vision a noisier, narrower picture than 1280x720 scaled down; move to 1280x720.
            if (version < 2 && cameraWidth == 640 && cameraHeight == 480)
            {
                cameraWidth = 1280;
                cameraHeight = 720;
            }
            version = CurrentVersion;
        }

        public void Save(string path = null)
        {
            path ??= FilePath;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonUtility.ToJson(this, true));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
            }
            catch (Exception e)
            {
                Debug.LogWarning("設定ファイルを保存できませんでした: " + e.Message);
            }
        }

        public AppSettings Clone() => JsonUtility.FromJson<AppSettings>(JsonUtility.ToJson(this));
    }
}
