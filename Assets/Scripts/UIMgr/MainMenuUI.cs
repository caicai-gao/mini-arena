// ============================================================================
// MainMenuUI.cs —— 主菜单 + 模式选择（UGUI + 内置 Arial，进 Play 不自动联网）
//
// 流程：
//   * Start 只显示主菜单，绝不发起任何网络连接；
//   * 「联机对战」-> 展开服务器/账号输入 -> 点「开始连接」才交给 SimpleDemoPanel 连接登录建房；
//   * 「人机对战」-> 生成 solo_四位随机数账号 -> 交给 SimpleDemoPanel 连接登录建房（房内自带训练机 bot）；
//   * 选定模式后主菜单整体隐藏，HUD 在进房后由 BattleHud 显示；
//   * 「退出游戏」-> 编辑器内 EditorApplication.isPlaying=false，打包后 Application.Quit()；
//   * 战斗内右侧面板「返回主菜单」-> ShowMenu() 重新显示主菜单。
// ============================================================================

using System;
using Game.Audio;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

namespace Game.UIMgr
{
    #region 共用 UGUI 工厂（供 MainMenuUI / BattleHud / SimpleDemoPanel 复用）

    /// <summary>运行时构建 UGUI 的公共工具：统一内置 Arial 与溢出策略、实测面板尺寸</summary>
    public static class UGuiFactory
    {
        private static Font arial;

        /// <summary>Unity 内置 Arial（2022 起内置字体名为 LegacyRuntime.ttf，无需 TMP/外部字体）</summary>
        public static Font Arial
        {
            get
            {
                if (arial == null)
                {
                    arial = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    if (arial == null) arial = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
                return arial;
            }
        }

        /// <summary>统一 Text 样式：不裁剪、不自适应、内置 Arial</summary>
        public static void ApplyTextStyle(Text text, int fontSize, TextAnchor anchor = TextAnchor.MiddleLeft,
            Color? color = null)
        {
            text.font = Arial;
            text.fontSize = fontSize;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.resizeTextForBestFit = false;
            text.alignment = anchor;
            text.color = color ?? new Color(0.9f, 0.95f, 1f, 1f);
            text.raycastTarget = false;
        }

        /// <summary>在 host 下获取或创建独立的屏幕覆盖 Canvas</summary>
        public static RectTransform EnsureCanvas(GameObject host, string canvasName, int sortingOrder)
        {
            Transform found = host.transform.Find(canvasName);
            GameObject go = found != null ? found.gameObject : new GameObject(canvasName);
            if (found == null) go.transform.SetParent(host.transform, false);

            Canvas canvas = go.GetComponent<Canvas>();
            if (canvas == null)
            {
                canvas = go.AddComponent<Canvas>();
                canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            }
            canvas.sortingOrder = sortingOrder;

            CanvasScaler scaler = go.GetComponent<CanvasScaler>();
            if (scaler == null)
            {
                scaler = go.AddComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(1920f, 1080f);
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.matchWidthOrHeight = 0.5f;
            }
            if (go.GetComponent<GraphicRaycaster>() == null) go.AddComponent<GraphicRaycaster>();
            return go.GetComponent<RectTransform>();
        }

        /// <summary>由锚点推导 pivot：点锚点时等于该锚点，拉伸锚点时取中心</summary>
        private static Vector2 PivotOf(Vector2 anchorMin, Vector2 anchorMax)
        {
            return new Vector2((anchorMin.x + anchorMax.x) * 0.5f, (anchorMin.y + anchorMax.y) * 0.5f);
        }

        /// <summary>创建一个 RectTransform 子物体</summary>
        public static RectTransform CreateRect(RectTransform parent, string name,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 size, Vector2 pos)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            RectTransform rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.sizeDelta = size;
            rt.anchoredPosition = pos;
            return rt;
        }

        /// <summary>创建纯色图片（通常用于面板背景）</summary>
        public static Image CreateImage(RectTransform parent, string name, Color color,
            Vector2 anchorMin, Vector2 anchorMax, Vector2 size, Vector2 pos)
        {
            RectTransform rt = CreateRect(parent, name, anchorMin, anchorMax,
                PivotOf(anchorMin, anchorMax), size, pos);
            Image img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = false;
            return img;
        }

        /// <summary>创建 Text（自动套用统一样式）</summary>
        public static Text CreateText(RectTransform parent, string name, string content, int fontSize,
            Color color, TextAnchor anchor, Vector2 anchorMin, Vector2 anchorMax, Vector2 size, Vector2 pos)
        {
            RectTransform rt = CreateRect(parent, name, anchorMin, anchorMax,
                PivotOf(anchorMin, anchorMax), size, pos);
            Text t = rt.gameObject.AddComponent<Text>();
            t.text = content;
            ApplyTextStyle(t, fontSize, anchor, color);
            return t;
        }

        /// <summary>创建按钮；所有按钮点击统一先播 ui_click 音效</summary>
        public static Button CreateButton(RectTransform parent, string name, string label, int fontSize,
            Vector2 size, Vector2 pos, UnityAction onClick, Vector2? anchor = null)
        {
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            RectTransform rt = CreateRect(parent, name, a, a, a, size, pos);
            Image img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0.10f, 0.20f, 0.26f, 0.96f);
            Button btn = rt.gameObject.AddComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = new Color(0.10f, 0.20f, 0.26f, 0.96f);
            cb.highlightedColor = new Color(0.18f, 0.38f, 0.46f, 1f);
            cb.pressedColor = new Color(0.24f, 0.52f, 0.60f, 1f);
            btn.colors = cb;

            Text t = CreateText(rt, "Label", label, fontSize, new Color(0.55f, 0.98f, 1f, 1f),
                TextAnchor.MiddleCenter, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            btn.onClick.AddListener(() =>
            {
                AudioManager.Play("ui_click");
                onClick?.Invoke();
            });
            return btn;
        }

        /// <summary>创建输入框（默认值为空字符串时仅显示占位提示）</summary>
        public static InputField CreateInput(RectTransform parent, string name, string value,
            string placeholder, int fontSize, Vector2 size, Vector2 pos, Vector2? anchor = null)
        {
            Vector2 a = anchor ?? new Vector2(0.5f, 0.5f);
            RectTransform rt = CreateRect(parent, name, a, a, a, size, pos);
            Image bg = rt.gameObject.AddComponent<Image>();
            bg.color = new Color(0.03f, 0.06f, 0.09f, 0.96f);
            InputField field = rt.gameObject.AddComponent<InputField>();
            field.text = value ?? string.Empty;

            Text shown = CreateText(rt, "Text", field.text, fontSize, new Color(0.95f, 0.98f, 1f, 1f),
                TextAnchor.MiddleLeft, Vector2.zero, Vector2.one, new Vector2(-16f, -4f), Vector2.zero);
            shown.raycastTarget = true;
            field.textComponent = shown;

            Text hint = CreateText(rt, "Placeholder", placeholder ?? string.Empty, fontSize,
                new Color(0.45f, 0.55f, 0.62f, 1f), TextAnchor.MiddleLeft,
                Vector2.zero, Vector2.one, new Vector2(-16f, -4f), Vector2.zero);
            field.placeholder = hint;
            return field;
        }

        /// <summary>
        /// 按内容实测面板尺寸：先 ForceUpdateCanvases()，再用 preferredWidth / preferredHeight 计算。
        /// 宽 = 最长行 preferredWidth + 左右各 padding；高 = 各行行高总和 + 行间距 + 上下各 padding，
        /// 行高 = 字号 × 1.4（且不小于该行 preferredHeight）。
        /// </summary>
        public static Vector2 MeasurePanel(int fontSize, float padding, float lineGap, params Text[] lines)
        {
            Canvas.ForceUpdateCanvases();
            float maxWidth = 0f;
            float totalHeight = 0f;
            float lineHeight = fontSize * 1.4f;
            for (int i = 0; i < lines.Length; i++)
            {
                Text t = lines[i];
                if (t == null) continue;
                maxWidth = Mathf.Max(maxWidth, t.preferredWidth);
                totalHeight += Mathf.Max(lineHeight, t.preferredHeight);
                if (i > 0) totalHeight += lineGap;
            }
            return new Vector2(maxWidth + padding * 2f, totalHeight + padding * 2f);
        }
    }

    #endregion

    /// <summary>主菜单：挂在 NetManager 上，由 DemoSceneBuilder / 运行时 Ensure 挂接</summary>
    public class MainMenuUI : MonoBehaviour
    {
        private const int BodyFontSize = 18;
        private const int TitleFontSize = 22;
        private const float ButtonW = 320f;
        private const float ButtonH = 64f;
        private const float ButtonGap = 24f;

        private RectTransform root;
        private GameObject mainGroup;
        private GameObject onlineGroup;
        private InputField serverInput;
        private InputField accountInput;

        /// <summary>主菜单是否处于显示态；BattleHud 据此强制隐藏，避免返回主菜单后残留 HUD</summary>
        public static bool IsMenuVisible { get; private set; }

        private void Awake()
        {
            // UGUI 点击必需：最先确保 EventSystem + StandaloneInputModule 存在
            UIRoot.EnsureEventSystem();
            AudioManager.Ensure();
            BuildUi();
        }

        private void Start()
        {
            ShowMenu();
        }

        /// <summary>显示主菜单（战斗「返回主菜单」时调用）</summary>
        public void ShowMenu()
        {
            IsMenuVisible = true;
            AudioManager.Ensure().StopBgm();
            // 主动隐藏战斗期 Canvas，确保主菜单下不残留 HUD / 联机面板
            Transform hudCanvas = transform.Find("BattleHudCanvas");
            if (hudCanvas != null) hudCanvas.gameObject.SetActive(false);
            Transform demoCanvas = transform.Find("DemoPanelCanvas");
            if (demoCanvas != null) demoCanvas.gameObject.SetActive(false);
            if (root != null) root.gameObject.SetActive(true);
            if (mainGroup != null) mainGroup.SetActive(true);
            if (onlineGroup != null) onlineGroup.SetActive(false);
            Debug.Log("[主菜单] 已显示");
        }

        /// <summary>隐藏整个主菜单（选定模式进入战斗时调用）</summary>
        public void HideMenu()
        {
            IsMenuVisible = false;
            if (root != null) root.gameObject.SetActive(false);
        }

        private void BuildUi()
        {
            root = UGuiFactory.EnsureCanvas(gameObject, "MainMenuCanvas", 100);
            root.gameObject.SetActive(true);
            // 清理可能残留的旧构建（编辑态挂载或重复 Awake），避免按钮重叠
            for (int i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);

            // 全屏深色遮罩（黑 0.80 alpha）：置于最底层（先创建）、铺满屏幕，raycastTarget=false 不吃点击，
            // 让主菜单成为干净暗底，避免底部键位提示白字叠在亮色集装箱贴图上
            UGuiFactory.CreateImage(root, "Backdrop", new Color(0f, 0f, 0f, 0.80f),
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            mainGroup = new GameObject("MainGroup", typeof(RectTransform));
            mainGroup.transform.SetParent(root, false);
            RectTransform mg = mainGroup.GetComponent<RectTransform>();
            mg.anchorMin = Vector2.zero;
            mg.anchorMax = Vector2.one;
            mg.sizeDelta = Vector2.zero;
            mg.anchoredPosition = Vector2.zero;

            UGuiFactory.CreateText(mg, "Title", "迷你竞技场", 44, new Color(0.55f, 0.98f, 1f, 1f),
                TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(600f, 70f), new Vector2(0f, 240f));
            UGuiFactory.CreateText(mg, "Subtitle", "MiniArena · 2D 俯视角对战 Demo", 20,
                new Color(0.72f, 0.84f, 0.92f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(700f, 36f), new Vector2(0f, 175f));

            float step = ButtonH + ButtonGap;
            UGuiFactory.CreateButton(mg, "BtnOnline", "联机对战", TitleFontSize,
                new Vector2(ButtonW, ButtonH), new Vector2(0f, 60f), OnOnline);
            UGuiFactory.CreateButton(mg, "BtnSolo", "人机对战", TitleFontSize,
                new Vector2(ButtonW, ButtonH), new Vector2(0f, 60f - step), OnSolo);
            UGuiFactory.CreateButton(mg, "BtnQuit", "退出游戏", TitleFontSize,
                new Vector2(ButtonW, ButtonH), new Vector2(0f, 60f - 2f * step), OnQuit);

            // 底部键位提示独立深色底衬（先创建，位于文字之下），确保白字在任何底图上清晰可读
            UGuiFactory.CreateImage(mg, "FooterBack", new Color(0f, 0f, 0f, 0.62f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(940f, 44f), new Vector2(0f, -230f));
            UGuiFactory.CreateText(mg, "Footer",
                "WASD 移动 · J 轻击 · 长按 J 重击 · Space 突进 · K 技能", BodyFontSize,
                new Color(0.78f, 0.88f, 0.96f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(900f, 34f), new Vector2(0f, -230f));

            // 联机对战展开区：居中容器卡片（720x400）收纳标签+输入框+按钮，整组水平居中
            onlineGroup = new GameObject("OnlineGroup", typeof(RectTransform));
            onlineGroup.transform.SetParent(root, false);
            RectTransform og = onlineGroup.GetComponent<RectTransform>();
            og.anchorMin = Vector2.zero;
            og.anchorMax = Vector2.one;
            og.sizeDelta = Vector2.zero;
            og.anchoredPosition = Vector2.zero;
            onlineGroup.SetActive(false);

            Vector2 center = new Vector2(0.5f, 0.5f);
            // 青色描边外框 + 深色内底（先创建，位于内容之下）
            UGuiFactory.CreateImage(og, "LoginCardBorder", new Color(0.35f, 0.85f, 1f, 0.85f),
                center, center, new Vector2(724f, 404f), Vector2.zero);
            RectTransform loginCard = UGuiFactory.CreateImage(og, "LoginCard",
                new Color(0.02f, 0.03f, 0.05f, 0.92f),
                center, center, new Vector2(720f, 400f), Vector2.zero).rectTransform;

            UGuiFactory.CreateText(loginCard, "LoginTitle", "联机对战", TitleFontSize,
                new Color(0.55f, 0.98f, 1f, 1f), TextAnchor.MiddleCenter,
                center, center, new Vector2(400f, 40f), new Vector2(0f, 150f));

            // 标签右对齐、输入框左对齐，水平间距 14px，行距统一 60px，整组水平居中
            const float labelX = -177f, inputX = 62f, labelW = 110f, inputW = 340f;
            const float row1Y = 70f, row2Y = 10f, rowH = 42f;
            UGuiFactory.CreateText(loginCard, "ServerLabel", "服务器", BodyFontSize,
                new Color(0.75f, 0.9f, 1f, 1f), TextAnchor.MiddleRight,
                center, center, new Vector2(labelW, 34f), new Vector2(labelX, row1Y));
            serverInput = UGuiFactory.CreateInput(loginCard, "ServerInput", "127.0.0.1:8888", "127.0.0.1:8888",
                BodyFontSize, new Vector2(inputW, rowH), new Vector2(inputX, row1Y));

            UGuiFactory.CreateText(loginCard, "AccountLabel", "账号", BodyFontSize,
                new Color(0.75f, 0.9f, 1f, 1f), TextAnchor.MiddleRight,
                center, center, new Vector2(labelW, 34f), new Vector2(labelX, row2Y));
            accountInput = UGuiFactory.CreateInput(loginCard, "AccountInput", "alice", "请输入账号",
                BodyFontSize, new Vector2(inputW, rowH), new Vector2(inputX, row2Y));

            // 两个按钮与容器水平居中
            UGuiFactory.CreateButton(loginCard, "BtnStartConnect", "开始连接", TitleFontSize,
                new Vector2(ButtonW, 56f), new Vector2(0f, -70f), OnStartConnect);
            UGuiFactory.CreateButton(loginCard, "BtnBack", "返回", BodyFontSize,
                new Vector2(200f, 44f), new Vector2(0f, -145f), () =>
                {
                    mainGroup.SetActive(true);
                    onlineGroup.SetActive(false);
                });
        }

        private void OnOnline()
        {
            Debug.Log("[主菜单] 选择 联机对战");
            mainGroup.SetActive(false);
            onlineGroup.SetActive(true);
        }

        private void OnStartConnect()
        {
            string addr = string.IsNullOrEmpty(serverInput?.text) ? "127.0.0.1:8888" : serverInput.text.Trim();
            string account = string.IsNullOrEmpty(accountInput?.text) ? "alice" : accountInput.text.Trim();
            StartMode(addr, account);
        }

        private void OnSolo()
        {
            Debug.Log("[主菜单] 选择 人机对战");
            string account = "solo_" + new System.Random().Next(1000, 10000);
            StartMode("127.0.0.1:8888", account);
        }

        /// <summary>进入选定模式：隐藏主菜单、启动 BGM、把连接流程交给 SimpleDemoPanel</summary>
        private void StartMode(string addr, string account)
        {
            HideMenu();
            AudioManager.Ensure().StartBgm();
            SimpleDemoPanel panel = FindObjectOfType<SimpleDemoPanel>();
            if (panel == null)
            {
                Debug.LogError("[主菜单] 未找到 SimpleDemoPanel，无法开始连接");
                return;
            }
            panel.StartFlow(addr, account);
        }

        private void OnQuit()
        {
            Debug.Log("[主菜单] 退出游戏");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        /// <summary>战斗内「返回主菜单」按钮调用：由 SimpleDemoPanel 先断开连接再回到这里</summary>
        public void ReturnFromBattle()
        {
            Debug.Log("[主菜单] 返回");
            ShowMenu();
        }
    }
}
