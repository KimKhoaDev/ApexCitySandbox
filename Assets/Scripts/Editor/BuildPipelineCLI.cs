using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace ApexCity.Editor
{
    /// <summary>
    /// Cross-platform Unity 6.3 LTS CLI Build Pipeline for:
    /// - Android (IL2CPP, ARM64 + ARMv7, Vulkan + GLES3 fallback, ASTC)
    /// - Windows x86_64 (IL2CPP, DX11/DX12)
    /// - macOS Intel x86_64 (IL2CPP/Mono, Metal, Intel 64-bit target architecture)
    /// Invoked automatically by GitHub Actions (game-ci/unity-builder) or Unity -batchmode.
    /// </summary>
    public static class BuildPipelineCLI
    {
        private const string MainScenePath = "Assets/Scenes/MainCity.unity";

        [MenuItem("ApexCity/Build/Android (ARM64 + ARMv7 Potato 60FPS)")]
        public static void BuildAndroid()
        {
            EnsureSceneExists();
            ConfigureCommonPlayerSettings();

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
            PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevel34;
            EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
            {
                UnityEngine.Rendering.GraphicsDeviceType.Vulkan,
                UnityEngine.Rendering.GraphicsDeviceType.OpenGLES3
            });

            ExecuteBuild(BuildTarget.Android, "Builds/Android/ApexCitySandbox.apk");
        }

        [MenuItem("ApexCity/Build/Windows x86_64 (IL2CPP DX11/DX12)")]
        public static void BuildWindows64()
        {
            EnsureSceneExists();
            ConfigureCommonPlayerSettings();

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[]
            {
                UnityEngine.Rendering.GraphicsDeviceType.Direct3D11,
                UnityEngine.Rendering.GraphicsDeviceType.Direct3D12
            });

            ExecuteBuild(BuildTarget.StandaloneWindows64, "Builds/Windows64/ApexCitySandbox.exe");
        }

        [MenuItem("ApexCity/Build/macOS Intel x86_64 (Metal)")]
        public static void BuildMacOSIntel64()
        {
            EnsureSceneExists();
            ConfigureCommonPlayerSettings();

            PlayerSettings.SetScriptingBackend(NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
            // Force Intel x86_64 architecture (Unity 6.3 LTS preserves x86_64 macOS support)
            EditorUserBuildSettings.SetPlatformSettings("OSXUniversal", "Architecture", "x64");
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneOSX, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneOSX, new[]
            {
                UnityEngine.Rendering.GraphicsDeviceType.Metal
            });

            ExecuteBuild(BuildTarget.StandaloneOSX, "Builds/macOS_Intel64/ApexCitySandbox.app");
        }

        /// <summary>
        /// Custom build method invoked by game-ci/unity-builder via customParameters.
        /// </summary>
        public static void BuildFromGameCI()
        {
            EnsureSceneExists();
            ConfigureCommonPlayerSettings();

            string[] args = Environment.GetCommandLineArgs();
            string customOut = GetArg(args, "-customBuildPath") ?? "Builds/ApexCitySandbox";
            BuildTarget target = EditorUserBuildSettings.activeBuildTarget;

            if (target == BuildTarget.Android)
            {
                PlayerSettings.SetScriptingBackend(NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
                PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64 | AndroidArchitecture.ARMv7;
                EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
            }
            else if (target == BuildTarget.StandaloneOSX)
            {
                EditorUserBuildSettings.SetPlatformSettings("OSXUniversal", "Architecture", "x64");
            }

            ExecuteBuild(target, customOut);
        }

        private static void ConfigureCommonPlayerSettings()
        {
            PlayerSettings.companyName = "ApexCityOpenSource";
            PlayerSettings.productName = "Apex City Sandbox";
            PlayerSettings.bundleVersion = "1.0.0";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.stripEngineCode = true;
            PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Android, ManagedStrippingLevel.Medium);
            PlayerSettings.SetManagedStrippingLevel(NamedBuildTarget.Standalone, ManagedStrippingLevel.Low);
        }

        private static void EnsureSceneExists()
        {
            if (!File.Exists(MainScenePath))
            {
                ApexCitySceneBuilder.BuildPlayableMainCityScene();
            }
        }

        private static void ExecuteBuild(BuildTarget target, string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && File.Exists(s.path))
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                scenes = new[] { MainScenePath };
            }

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputPath,
                target = target,
                options = BuildOptions.CompressWithLz4
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"[ApexCity] Build failed for {target}: {report.summary.result} ({report.summary.totalErrors} errors)");
            }

            Debug.Log($"[ApexCity] Build succeeded for {target} -> {outputPath} ({report.summary.totalSize / (1024f * 1024f):F1} MB)");
        }

        private static string GetArg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == name) return args[i + 1];
            }
            return null;
        }
    }
}
