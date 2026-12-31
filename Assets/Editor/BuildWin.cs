using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using System.IO;

/// <summary>
/// 一键打包 Windows 64 位可执行程序（双击即可运行）。
/// 菜单：Tools / 打包 Windows 演示版
/// 输出：工程根目录/Build/MiniArena/MiniArena.exe
/// </summary>
public static class BuildWin
{
    [MenuItem("Tools/打包 Windows 演示版")]
    public static void Build()
    {
        // Application.dataPath = <工程根>/Assets，退一级拿工程根
        string projectRoot = Directory.GetParent(Application.dataPath).FullName;
        string outDir = Path.Combine(projectRoot, "Build", "MiniArena");
        Directory.CreateDirectory(outDir);

        string scenePath = "Assets/Scenes/BattleDemo.unity";
        if (!File.Exists(Path.Combine(projectRoot, scenePath)))
        {
            Debug.LogError("[Build] 找不到场景：" + scenePath);
            return;
        }

        var options = new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            locationPathName = Path.Combine(outDir, "MiniArena.exe"),
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.None
        };

        Debug.Log("[Build] 开始打包 → " + options.locationPathName);
        BuildReport report = BuildPipeline.BuildPlayer(options);
        BuildSummary s = report.summary;

        if (s.result == BuildResult.Succeeded)
        {
            Debug.Log("[Build] 成功｜路径=" + s.outputPath
                      + "｜大小=" + (s.totalSize / 1024f / 1024f).ToString("0.0") + " MB"
                      + "｜耗时=" + s.totalTime.TotalSeconds.ToString("0.0") + " 秒");
        }
        else
        {
            Debug.LogError("[Build] 失败｜result=" + s.result + "｜errors=" + s.totalErrors);
        }
    }
}
