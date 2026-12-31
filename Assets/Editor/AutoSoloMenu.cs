// ============================================================================
// AutoSoloMenu.cs —— 自动化测试辅助（仅编辑器）
//
// 目的：让自动化脚本不必靠点击 Game 视图里的 UGUI 按钮就能进入「人机对战」。
// 用法：Play 之后按 Ctrl+Shift+Q（或菜单 Tools/开始人机对战），等价于点主菜单的「人机对战」。
// 说明：只在编辑器里生效，不会打进 exe；如不需要可在打包前删除本文件。
// ============================================================================

using System.Reflection;
using UnityEditor;
using UnityEngine;

public static class AutoSoloMenu
{
    [MenuItem("Tools/开始人机对战 %#q")]
    public static void StartSolo()
    {
        var ui = Object.FindObjectOfType<Game.UIMgr.MainMenuUI>();
        if (ui == null)
        {
            Debug.LogWarning("[AutoSolo] 场景里没有 MainMenuUI（可能已经在战斗里）");
            return;
        }

        var m = typeof(Game.UIMgr.MainMenuUI).GetMethod(
            "OnSolo",
            BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
        if (m == null)
        {
            Debug.LogError("[AutoSolo] 找不到 MainMenuUI.OnSolo");
            return;
        }

        m.Invoke(ui, null);
        Debug.Log("[AutoSolo] 已通过快捷键触发「人机对战」");
    }
}
