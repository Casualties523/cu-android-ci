using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

/// <summary>
/// CI 构建入口：由 game-ci 以 -executeMethod AndroidBuilder.Build 调用。
/// 目标：把 PC 1.0.2 反导出的工程打成 Android APK（Mono 后端 / ARM64）。
/// </summary>
public static class AndroidBuilder
{
    public static void Build()
    {
        ConfigurePlayer();

        var scenes = CollectScenes();
        if (scenes.Count == 0)
        {
            Debug.LogError("[CI] 没有找到任何场景，无法构建");
            EditorApplication.Exit(2);
            return;
        }

        Directory.CreateDirectory("build");
        var outputPath = "build/cu-1.0.2.apk";

        var options = new BuildPlayerOptions
        {
            scenes = scenes.ToArray(),
            locationPathName = outputPath,
            target = BuildTarget.Android,
            targetGroup = BuildTargetGroup.Android,
            options = BuildOptions.None
        };

        Debug.Log("[CI] 开始构建，场景数: " + scenes.Count + " -> " + outputPath);
        var report = BuildPipeline.BuildPlayer(options);
        var summary = report.summary;
        Debug.Log(string.Format("[CI] 结果={0} 大小={1} 错误数={2} 用时={3}",
            summary.result, summary.totalSize, summary.totalErrors, summary.totalTime));

        if (summary.result != BuildResult.Succeeded)
        {
            EditorApplication.Exit(3);
        }
    }

    private static void ConfigurePlayer()
    {
        // 把工具链路径写进 EditorPrefs，避免 "JDK not found"
        var ejdk = System.Environment.GetEnvironmentVariable("UNITY_JDK");
        var esdk = System.Environment.GetEnvironmentVariable("UNITY_SDK");
        var endk = System.Environment.GetEnvironmentVariable("UNITY_NDK");
        if (!string.IsNullOrEmpty(ejdk)) EditorPrefs.SetString("JdkPath", ejdk);
        if (!string.IsNullOrEmpty(esdk)) EditorPrefs.SetString("AndroidSdkRoot", esdk);
        if (!string.IsNullOrEmpty(endk)) EditorPrefs.SetString("AndroidNdkRoot", endk);
        Debug.Log("[CI] jdk=" + ejdk + " sdk=" + esdk + " ndk=" + endk);

        PlayerSettings.companyName = "CasualtiesUnknown";
        PlayerSettings.productName = "Casualties Unknown";
        PlayerSettings.bundleVersion = "1.0.2";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.cu.custom102");
        PlayerSettings.Android.bundleVersionCode = 102;

        // Android 下 Mono 后端不支持 ARM64（会报 Target architecture not specified），
        // 必须 IL2CPP + ARM64 才能打出能装在骁龙 865 上的包。
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Android, ApiCompatibilityLevel.NET_Standard_2_0);
        PlayerSettings.SetIl2CppCompilerConfiguration(BuildTargetGroup.Android, Il2CppCompilerConfiguration.Release);
        // 反导出工程里大量按名字反射/反序列化的类型，关掉托管裁剪避免被裁坏
        PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Disabled);
        // SetIl2CppCodeGeneration 在 2022.3 的流转里存在但类型不可见，Release 配置默认即 OptimizeSpeed，此处不设

        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        Debug.Log("[CI] backend=IL2CPP arch=" + PlayerSettings.Android.targetArchitectures +
                  " strip=" + PlayerSettings.GetManagedStrippingLevel(BuildTargetGroup.Android));
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel24;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;

        // 横竖屏与原作一致（横屏）
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;

        PlayerSettings.graphicsJobs = false;
        PlayerSettings.colorSpace = ColorSpace.Linear;
    }

    private static List<string> CollectScenes()
    {
        var scenes = new List<string>();

        foreach (var s in EditorBuildSettings.scenes)
        {
            if (s != null && s.enabled && File.Exists(s.path))
            {
                scenes.Add(s.path);
            }
        }

        if (scenes.Count > 0)
        {
            return scenes;
        }

        // 兜底：把 Assets 下所有 .unity 收进来
        foreach (var path in Directory.GetFiles("Assets", "*.unity", SearchOption.AllDirectories))
        {
            scenes.Add(path.Replace("\\", "/"));
        }

        return scenes;
    }
}
