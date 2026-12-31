// ============================================================================
// UIRoot.cs —— 全项目唯一的 EventSystem 启动器（UGUI 点击必需）
//
// 背景：
//   activeInputHandler=0（旧 Input Manager），工程未安装 Input System 包，
//   因此 UGUI 交互只能用 StandaloneInputModule + EventSystem。
//   仅有 Canvas + GraphicRaycaster 无法产生点击，必须补上 EventSystem。
//
// 约定：
//   * EnsureEventSystem() 是全项目唯一创建 EventSystem 的地方；
//   * 幂等：已存在则直接复用，不重复创建；
//   * DontDestroyOnLoad 保护，切场景不丢失；
//   * 在 MainMenuUI 初始化最先调用。
// ============================================================================

using UnityEngine;
using UnityEngine.EventSystems;

namespace Game.UIMgr
{
    /// <summary>UGUI 事件系统根：幂等创建 EventSystem + StandaloneInputModule</summary>
    public static class UIRoot
    {
        /// <summary>
        /// 确保场景中存在唯一的 EventSystem 与 StandaloneInputModule。
        /// 重复调用安全，不会创建多个实例。
        /// </summary>
        public static EventSystem EnsureEventSystem()
        {
            EventSystem es = EventSystem.current;
            if (es == null) es = Object.FindObjectOfType<EventSystem>();
            if (es != null)
            {
                // 兜底：已有 EventSystem 但缺 InputModule 时补挂（同样只在此处处理）
                if (es.GetComponent<StandaloneInputModule>() == null
                    && es.GetComponent<BaseInputModule>() == null)
                {
                    es.gameObject.AddComponent<StandaloneInputModule>();
                }
                return es;
            }

            GameObject go = new GameObject("EventSystem");
            es = go.AddComponent<EventSystem>();
            go.AddComponent<StandaloneInputModule>();
            Object.DontDestroyOnLoad(go);
            Debug.Log("[UIRoot] 已创建 EventSystem + StandaloneInputModule（旧 Input Manager）");
            return es;
        }
    }
}
