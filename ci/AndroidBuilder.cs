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

    private static string Pick(string[] c)
    {
        foreach (var x in c) if (!string.IsNullOrEmpty(x) && Directory.Exists(x)) return x;
        return null;
    }

    private static void SetStatic(System.Type t, string prop, string v)
    {
        if (string.IsNullOrEmpty(v)) return;
        try
        {
            var p = t.GetProperty(prop, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (p != null && p.CanWrite) { p.SetValue(null, v); return; }
        }
        catch (System.Exception e) { Debug.LogWarning("[CI] set " + prop + " fail: " + e.Message); }
    }

    private static void ConfigurePlayer()
    {
        // 把工具链路径写进 EditorPrefs，避免 "JDK not found"
        var player = Path.Combine(EditorApplication.applicationContentsPath, "PlaybackEngines/AndroidPlayer");
        var jdk = Pick(new[] { Path.Combine(player, "OpenJDK"),
            System.Environment.GetEnvironmentVariable("UNITY_JDK"),
            System.Environment.GetEnvironmentVariable("JAVA_HOME_11_X64"),
            System.Environment.GetEnvironmentVariable("JAVA_HOME_17_X64"),
            System.Environment.GetEnvironmentVariable("JAVA_HOME") });
        var sdk = Pick(new[] { Path.Combine(player, "SDK"), System.Environment.GetEnvironmentVariable("UNITY_SDK") });
        var ndk = Pick(new[] { Path.Combine(player, "NDK"), System.Environment.GetEnvironmentVariable("UNITY_NDK") });
        Debug.Log("[CI] tools jdk=" + jdk + " sdk=" + sdk + " ndk=" + ndk);
        if (!string.IsNullOrEmpty(jdk)) EditorPrefs.SetString("JdkPath", jdk);
        if (!string.IsNullOrEmpty(sdk)) EditorPrefs.SetString("AndroidSdkRoot", sdk);
        if (!string.IsNullOrEmpty(ndk)) EditorPrefs.SetString("AndroidNdkRoot", ndk);
        // 反射写 UnityEditor.Android.AndroidExternalToolsSettings（直接引用有程序集可见性风险）
        foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = asm.GetType("UnityEditor.Android.AndroidExternalToolsSettings");
            if (t == null) continue;
            SetStatic(t, "jdkRootPath", jdk);
            SetStatic(t, "sdkRootPath", sdk);
            SetStatic(t, "ndkRootPath", ndk);
            Debug.Log("[CI] AndroidExternalToolsSettings <- " + asm.GetName().Name);
            break;
        }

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

        // 图形 API：Android 默认走 GLES3.0，而 URP 的 FinalPost / BokehDepthOfField 等
        // 后处理 shader 声明了 #pragma target 4.5，GLES3.0 编不出来 -> 后处理链断（画面亮平/发黑）。
        // Vulkan 支持 target 4.5，优先它，GLES3 兜底。
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        // 只留 Vulkan：GLES3.0 编不了 #pragma target 4.5 的 FinalPost，而且两套 API 会让变体翻倍。
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
        {
            UnityEngine.Rendering.GraphicsDeviceType.Vulkan
        });
        Debug.Log("[CI] gfxapis=" + string.Join(",", System.Array.ConvertAll(
            PlayerSettings.GetGraphicsAPIs(BuildTarget.Android), x => x.ToString())));

        // 横屏：显式锁 LandscapeLeft，避免 AutoRotation 在系统旋转锁闭时被当成竖屏，
        // Unity 读到 1080x2340 竖屏分辨率，UI 按 Screen.height/1080 被整体放大。
        // 注意：PlayerSettings.useOSAutoRotation 是 Unity 6 的 API，2022.3 没有（会 CS0117 编译失败）。
        // 2022.3 的正确做法是固定 defaultInterfaceOrientation 并把 portrait 旋转位关掉。
        // 坑：四个 allowedAutorotateTo* 全 false 时，运行期 Screen.orientation = LandscapeLeft
        // 会被 Unity 拒绝（没有可用旋转位），清单也回落成 unspecified(0)，窗口仍按竖屏起。
        // 所以 landscape 两个位必须保持 true，只关 portrait。
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;
        PlayerSettings.allowedAutorotateToPortrait = false;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        Debug.Log("[CI] orientation=LandscapeLeft autorotate L=" + PlayerSettings.allowedAutorotateToLandscapeLeft +
                  " R=" + PlayerSettings.allowedAutorotateToLandscapeRight +
                  " P=" + PlayerSettings.allowedAutorotateToPortrait +
                  " PU=" + PlayerSettings.allowedAutorotateToPortraitUpsideDown);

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
