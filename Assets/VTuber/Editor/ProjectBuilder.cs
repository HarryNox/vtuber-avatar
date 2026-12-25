using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VTuber.App;
using Debug = UnityEngine.Debug;

namespace VTuber.Editor
{
    public sealed class ProjectBuilder : IPostprocessBuildWithReport
    {
        const string ScenePath = "Assets/VTuber/Scenes/Main.unity";
        const string PluginPath = "Assets/Plugins/macOS/VTFaceTracker.bundle";
        const string CameraUsage = "顔の表情と頭の動きをアバターに反映するためにカメラを使います。映像は外部に送信されません。";
        const string MicUsage = "話している声に合わせてアバターの口を動かすためにマイクを使います。音声は外部に送信されません。";

        static readonly string[] RuntimeShaders =
        {
            "VRM10/MToon10", "UniGLTF/UniUnlit", "Hidden/UniGLTF/StandardMapImporter", "Standard",
        };

        public int callbackOrder => 100;

        [MenuItem("VTuber/Setup Project")]
        public static void Setup()
        {
            PlayerSettings.companyName = "VTuberAvatar";
            PlayerSettings.productName = "VTuber Avatar";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Standalone, "local.vtuber.avatar");
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.runInBackground = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.allowFullscreenSwitch = true;
            PlayerSettings.macRetinaSupport = true;
            PlayerSettings.usePlayerLog = true;
            PlayerSettings.SplashScreen.show = false;
            PlayerSettings.iOS.cameraUsageDescription = CameraUsage;
            PlayerSettings.iOS.microphoneUsageDescription = MicUsage;
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetApiCompatibilityLevel(NamedBuildTarget.Standalone, ApiCompatibilityLevel.NET_Standard);
#if UNITY_EDITOR_OSX
            UnityEditor.OSXStandalone.UserBuildSettings.architecture = UnityEditor.Build.OSArchitecture.ARM64;
#endif
            // Spout shares Direct3D textures; Direct3D 11 runs on every PC that can run the app.
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            QualitySettings.vSyncCount = 0;
            QualitySettings.antiAliasing = 0;
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;

            ConfigurePlugin();
            IncludeShaders();
            CreateScene();
            AssetDatabase.SaveAssets();
            Debug.Log("[VTuber] project setup done");
        }

        static void ConfigurePlugin()
        {
            AssetDatabase.ImportAsset(PluginPath, ImportAssetOptions.ForceUpdate);
            if (AssetImporter.GetAtPath(PluginPath) is not PluginImporter plugin)
            {
                Debug.LogError("[VTuber] native plugin not found: " + PluginPath);
                return;
            }
            plugin.SetCompatibleWithAnyPlatform(false);
            plugin.SetCompatibleWithEditor(true);
            plugin.SetEditorData("OS", "OSX");
            plugin.SetEditorData("CPU", "AnyCPU");
            plugin.SetCompatibleWithPlatform(BuildTarget.StandaloneOSX, true);
            plugin.SetPlatformData(BuildTarget.StandaloneOSX, "CPU", "AnyCPU");
            plugin.SetCompatibleWithPlatform(BuildTarget.StandaloneWindows64, false);
            plugin.SaveAndReimport();
        }

        static void IncludeShaders()
        {
            var graphics = AssetDatabase.LoadAssetAtPath<GraphicsSettings>("ProjectSettings/GraphicsSettings.asset");
            var so = new SerializedObject(graphics);
            var list = so.FindProperty("m_AlwaysIncludedShaders");
            foreach (var name in RuntimeShaders)
            {
                var shader = Shader.Find(name);
                if (shader == null)
                {
                    Debug.LogError("[VTuber] shader not found: " + name);
                    continue;
                }
                bool exists = false;
                for (int i = 0; i < list.arraySize; i++)
                    if (list.GetArrayElementAtIndex(i).objectReferenceValue == shader) exists = true;
                if (exists) continue;
                list.InsertArrayElementAtIndex(list.arraySize);
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
            }
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void CreateScene()
        {
            if (File.Exists(ScenePath))
            {
                EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
                return;
            }
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var app = new GameObject("App").AddComponent<AppMain>();
            var so = new SerializedObject(app);
            so.FindProperty("_compositeShader").objectReferenceValue = Shader.Find("Hidden/VTuber/OutputComposite");
            so.FindProperty("_previewShader").objectReferenceValue = Shader.Find("Hidden/VTuber/PreviewChecker");
            so.ApplyModifiedPropertiesWithoutUndo();

            var display = new GameObject("Display Camera").AddComponent<Camera>();
            display.clearFlags = CameraClearFlags.SolidColor;
            display.backgroundColor = new Color(0.05f, 0.05f, 0.06f);
            display.cullingMask = 0;
            display.depth = -10;

            RenderSettings.skybox = null;
            RenderSettings.ambientMode = AmbientMode.Flat;
            Lightmapping.lightingSettings = null;
            Directory.CreateDirectory(Path.GetDirectoryName(ScenePath));
            EditorSceneManager.SaveScene(scene, ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        }

        public static void Build() => Build(BuildTarget.StandaloneOSX, "Build/VTuberAvatar.app");

        public static void BuildWindows() => Build(BuildTarget.StandaloneWindows64, "Build/Windows/VTuberAvatar.exe");

        static void Build(BuildTarget target, string output)
        {
            Setup();
            string wanted = Environment.GetEnvironmentVariable("VT_BUILD_PATH");
            if (!string.IsNullOrEmpty(wanted)) output = wanted;
            var options = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = target,
                options = BuildOptions.None,
            };
            var report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            Debug.Log($"[VTuber] build result={summary.result} errors={summary.totalErrors} warnings={summary.totalWarnings} size={summary.totalSize / (1024 * 1024)}MB time={summary.totalTime}");
            foreach (var step in report.steps)
                foreach (var m in step.messages.Where(m => m.type is LogType.Warning or LogType.Error or LogType.Exception))
                    Debug.Log($"[VTuber] build {m.type}: {m.content}");
            if (summary.result != BuildResult.Succeeded) EditorApplication.Exit(1);
        }

        public void OnPostprocessBuild(BuildReport report)
        {
            string app = report.summary.outputPath;
            bool mac = report.summary.platform == BuildTarget.StandaloneOSX;
            var left = BuildPaths.Remove(mac ? app : Path.GetDirectoryName(app), out int cleaned);
            if (left.Count > 0) throw new BuildFailedException("the build still names the folder it was made in: " + string.Join(", ", left.Select(Path.GetFileName)));
            Debug.Log($"[VTuber] folder names removed from {cleaned} files");
            if (!mac) return;
            string plist = Path.Combine(app, "Contents/Info.plist");
            if (!File.Exists(plist)) return;
            SetPlist(plist, "NSCameraUsageDescription", CameraUsage);
            SetPlist(plist, "NSMicrophoneUsageDescription", MicUsage);
            SetPlist(plist, "CFBundleDisplayName", "VTuber Avatar");
            SetPlist(plist, "LSApplicationCategoryType", "public.app-category.video");
            Run("/usr/bin/codesign", $"--force --deep --sign - \"{app}\"");
        }

        static void SetPlist(string plist, string key, string value) =>
            Run("/usr/bin/plutil", $"-replace {key} -string \"{value}\" \"{plist}\"");

        static void Run(string file, string args)
        {
            var psi = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            using var p = Process.Start(psi);
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0) Debug.LogError($"[VTuber] {Path.GetFileName(file)} failed: {err}");
        }
    }
}
