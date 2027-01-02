using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace QuestCameraKit.Editor
{
    public static class SampleBuild
    {
        // Unity -batchmode -quit -buildTarget Android -executeMethod QuestCameraKit.Editor.SampleBuild.Build
        //       -sampleScene ColorPicker -apk /absolute/path/ColorPicker.apk [-release]
        public static void Build()
        {
            var args = Environment.GetCommandLineArgs();
            var sceneName = Argument(args, "-sampleScene", "AllSamples");
            var apk = Path.GetFullPath(Argument(args, "-apk", Path.Combine(Application.dataPath, "../../Builds", sceneName + ".apk")));
            var release = Array.IndexOf(args, "-release") >= 0;
            BuildScene(sceneName, apk, release);
        }

        public static void BuildSceneInteractive(string sceneName)
        {
            var defaultDir = Path.GetFullPath(Path.Combine(Application.dataPath, "../../Builds"));
            Directory.CreateDirectory(defaultDir);
            var apk = EditorUtility.SaveFilePanel($"Build Quest APK ({sceneName})", defaultDir, sceneName + ".apk", "apk");
            if (string.IsNullOrEmpty(apk)) return;
            try
            {
                BuildScene(sceneName, apk);
                EditorUtility.RevealInFinder(apk);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Build Failed", e.Message, "OK");
            }
        }

        public static void BuildScene(string sceneName, string apk, bool release = false)
        {
            var paths = AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Samples" })
                .Select(AssetDatabase.GUIDToAssetPath).Where(p => sceneName == "AllSamples"
                    ? Path.GetFileNameWithoutExtension(p) != "WebRTC-SingleClient"
                    : Path.GetFileNameWithoutExtension(p) == sceneName).OrderBy(p => p).ToArray();
            if (paths.Length == 0 || (sceneName != "AllSamples" && paths.Length != 1))
                throw new ArgumentException($"Expected exactly one sample scene named {sceneName}.");

            Directory.CreateDirectory(Path.GetDirectoryName(apk));
            var originalId = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
            var originalName = PlayerSettings.productName;
            try
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android,
                    "com.xrdevrob.questcamerakit." + sceneName.Replace("-", "").ToLowerInvariant());
                PlayerSettings.productName = sceneName == "AllSamples" ? "QuestCameraKit" : "QuestCameraKit - " + sceneName;
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
                if (PlayerSettings.Android.targetSdkVersion == AndroidSdkVersions.AndroidApiLevelAuto)
                    PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;

                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = paths,
                    target = BuildTarget.Android,
                    locationPathName = apk,
                    options = release ? BuildOptions.None : BuildOptions.Development
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException($"{sceneName} build failed: {report.summary.result}, {report.summary.totalErrors} errors.");
                Debug.Log($"Built {sceneName} ({(release ? "Release" : "Development")}): {apk} ({report.summary.totalSize} bytes).");
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.Android, originalId);
                PlayerSettings.productName = originalName;
                AssetDatabase.SaveAssets();
            }
        }

        // Unity -batchmode -quit -buildTarget OSXUniversal -executeMethod QuestCameraKit.Editor.SampleBuild.BuildMacOS
        //       -out /absolute/path/Builds/QuestCameraKit-macOS.app
        public static void BuildMacOS()
        {
            var args = Environment.GetCommandLineArgs();
            var output = Path.GetFullPath(Argument(args, "-out",
                Path.Combine(Application.dataPath, "../../Builds/QuestCameraKit-macOS.app")));
            var paths = AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Samples" })
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetFileNameWithoutExtension(p) != "WebRTC-SingleClient")
                .OrderBy(p => p)
                .ToArray();
            if (paths.Length == 0)
                throw new InvalidOperationException("No headset sample scenes found for macOS OpenXR build.");

            Directory.CreateDirectory(Path.GetDirectoryName(output));
            var originalMicDesc = PlayerSettings.macOS.microphoneUsageDescription;
            if (string.IsNullOrWhiteSpace(originalMicDesc))
            {
                PlayerSettings.macOS.microphoneUsageDescription = "Used by the Image + Voice AI sample to record spoken prompts.";
            }

            try
            {
                var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
                {
                    scenes = paths,
                    target = BuildTarget.StandaloneOSX,
                    locationPathName = output,
                    options = BuildOptions.Development
                });
                if (report.summary.result != BuildResult.Succeeded)
                    throw new InvalidOperationException($"macOS OpenXR build failed: {report.summary.result}, {report.summary.totalErrors} errors.");

                // Unity's OpenXR plugin loads "openxr_loader.dylib" from PlugIns, and MRUK looks for
                // Contents/Plugins/ARM64/libmrutilitykitshared.dylib on Apple Silicon players.
                CopyMacOpenXrAndMrukLibraries(output);
                Debug.Log($"Built macOS OpenXR player: {output} ({report.summary.totalSize} bytes).");
            }
            finally
            {
                PlayerSettings.macOS.microphoneUsageDescription = originalMicDesc;
            }
        }

        private static void CopyMacOpenXrAndMrukLibraries(string appBundlePath)
        {
            var plugins = Path.Combine(appBundlePath, "Contents", "PlugIns");
            foreach (var source in new[]
            {
                Path.Combine(plugins, "ARM64", "libopenxr_loader.dylib"),
                Path.Combine(plugins, "libopenxr_loader.dylib")
            })
            {
                if (!File.Exists(source)) continue;
                File.Copy(source, Path.Combine(plugins, "openxr_loader.dylib"), true);
                break;
            }

            var mrukDylib = Directory.GetFiles(
                Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/PackageCache")),
                "libmrutilitykitshared.dylib",
                SearchOption.AllDirectories)
                .FirstOrDefault(p => p.Contains("MacArm"));
            if (!string.IsNullOrEmpty(mrukDylib))
            {
                var targetDir = Path.Combine(appBundlePath, "Contents", "Plugins", "ARM64");
                Directory.CreateDirectory(targetDir);
                File.Copy(mrukDylib, Path.Combine(targetDir, "libmrutilitykitshared.dylib"), true);
            }
        }

        private static string Argument(string[] args, string key, string fallback)
        {
            var index = Array.IndexOf(args, key);
            if (index < 0) return fallback;
            if (index + 1 >= args.Length || args[index + 1].StartsWith("-"))
                throw new ArgumentException($"{key} requires a value.");
            return args[index + 1];
        }
    }
}
