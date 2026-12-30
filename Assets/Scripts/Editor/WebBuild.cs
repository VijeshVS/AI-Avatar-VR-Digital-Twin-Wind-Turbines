using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Vrar.EditorTools
{
    /// <summary>
    /// Batchmode and menu entry point for exporting an uncompressed WebGL build
    /// ready for static hosting (e.g. GitHub Pages).
    /// </summary>
    public static class WebBuild
    {
        public const string DefaultOutputDirectory = "Builds/WebGL";

        [MenuItem("VRAR/Build/Export WebGL")]
        public static void BuildWebGL()
        {
            string outputDir = GetOutputDirectory();
            Directory.CreateDirectory(outputDir);

            // Bake runtime materials so VRAR/ProceduralSky is referenced in Resources
            // and never stripped from the WebGL player build.
            EnvironmentAssets.EnsureRuntimeMaterials();

            string[] scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();
            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("No enabled scenes found in EditorBuildSettings.");
            }

            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.decompressionFallback = false;

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputDir,
                target = BuildTarget.WebGL,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"WebGL build failed: {summary.result} ({summary.totalErrors} errors, {summary.totalWarnings} warnings)");
            }

            Debug.Log($"[VRAR] WebGL build succeeded at '{outputDir}' ({summary.totalSize / (1024f * 1024f):0.0} MB in {summary.totalTime.TotalSeconds:0.0}s).");
        }

        private static string GetOutputDirectory()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "-webglOutput" && !string.IsNullOrWhiteSpace(args[i + 1]))
                {
                    return args[i + 1];
                }
            }

            return DefaultOutputDirectory;
        }
    }
}
