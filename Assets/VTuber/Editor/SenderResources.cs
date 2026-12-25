using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using VTuber.App;

namespace VTuber.Editor
{
    // Gives the scene the resources of the texture sharing system of the platform it is built for (Syphon on macOS, Spout
    // on Windows) and leaves the other package out of the player.
    public sealed class SenderResources : IProcessSceneWithReport, IFilterBuildAssemblies
    {
        const string SyphonResources = "Packages/jp.keijiro.klak.syphon/Internal/SyphonResources.asset";
        const string SpoutResources = "Packages/jp.keijiro.klak.spout/Editor/SpoutResources.asset";
        const string SyphonAssembly = "Klak.Syphon.Runtime.dll", SpoutAssembly = "Klak.Spout.Runtime.dll";

        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // Without a report the scene is entering play mode in the editor.
            var target = report != null ? report.summary.platform
                : Application.platform == RuntimePlatform.WindowsEditor ? BuildTarget.StandaloneWindows64 : BuildTarget.StandaloneOSX;
            string path = target == BuildTarget.StandaloneOSX ? SyphonResources : target == BuildTarget.StandaloneWindows64 ? SpoutResources : null;
            if (path == null) return;
            var resources = AssetDatabase.LoadAssetAtPath<ScriptableObject>(path);
            if (resources == null) Debug.LogError("[VTuber] not found: " + path);
            foreach (var app in scene.GetRootGameObjects().SelectMany(o => o.GetComponentsInChildren<AppMain>(true)))
            {
                var so = new SerializedObject(app);
                so.FindProperty("_senderResources").objectReferenceValue = resources;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        public string[] OnFilterAssemblies(BuildOptions options, string[] assemblies)
        {
            var target = EditorUserBuildSettings.activeBuildTarget;
            return assemblies.Where(a => !(a.EndsWith(SyphonAssembly) && target != BuildTarget.StandaloneOSX)
                                      && !(a.EndsWith(SpoutAssembly) && target != BuildTarget.StandaloneWindows64)).ToArray();
        }
    }
}
