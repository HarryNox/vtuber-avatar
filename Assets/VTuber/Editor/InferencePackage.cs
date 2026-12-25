using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace VTuber.Editor
{
    // Keeps what the app does not use of the inference package (Sentis) out of the player.
    public sealed class InferencePackage : IPreprocessBuildWithReport, IPreprocessShaders, IPreprocessComputeShaders
    {
        public int callbackOrder => 0;

        // App UI only serves Sentis' windows in the editor. AppUISettings.asset switches its scripts off for players.
        public void OnPreprocessBuild(BuildReport report)
        {
            foreach (var plugin in PluginImporter.GetAllImporters())
                if (plugin.isNativePlugin && plugin.assetPath.StartsWith("Packages/com.unity.dt.app-ui/")) plugin.SetIncludeInBuildDelegate(_ => false);
            // Nothing is compiled from these shaders any more; what the editor remembers from earlier builds would be reported again.
            foreach (var guid in AssetDatabase.FindAssets("t:Shader", new[] { "Packages/com.unity.ai.inference" }))
                ShaderUtil.ClearShaderMessages(AssetDatabase.LoadAssetAtPath<Shader>(AssetDatabase.GUIDToAssetPath(guid)));
        }

        // The tracking models run on compute shaders. The pixel shaders are for GPUs without them; the compute backend only
        // looks up STFT while it starts.
        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (shader.name.StartsWith("Hidden/Sentis/") && shader.name != "Hidden/Sentis/STFT") data.Clear();
        }

        // Grouped convolutions with a transposed output do not exist (the compiler warns about each of them).
        public void OnProcessComputeShader(ComputeShader shader, string kernelName, IList<ShaderCompilerData> data)
        {
            if (shader.name != "ConvGeneric" || !kernelName.Contains("OutTransposed")) return;
            for (int i = data.Count - 1; i >= 0; i--)
                foreach (var keyword in data[i].shaderKeywordSet.GetShaderKeywords())
                {
                    if (!keyword.name.StartsWith("GROUP_")) continue;
                    data.RemoveAt(i);
                    break;
                }
        }
    }
}
