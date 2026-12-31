// ============================================================================
// WorldLabel.cs —— 统一的世界空间文字能力（UGUI + 内置 Arial，根治旧世界文字汉字乱码）
//
// 背景：
//   旧版世界文字用系统动态字体，在打包后字符图集不重建，中文渲染成白色方块。
//   HUD 用 UGUI + Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")
//   显示中文完全正常，因此世界空间文字也统一改为 WorldSpace Canvas + UGUI Text。
//
// 约定：
//   * 每个标签自带一个 WorldSpace Canvas（sortingOrder=60，盖在角色精灵与血条之上），
//     RectTransform.localScale=0.01，CanvasScaler，UGUI Text 字号约 34（视觉约 0.34 米高）；
//   * 字体统一 Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf")（与 HUD 同源）；
//   * 对外：Attach / SetText / SpawnFloat。
// ============================================================================

using UnityEngine;
using UnityEngine.UI;

namespace Game.Battle
{
    /// <summary>世界空间 UGUI 文字工厂：替代旧世界文字，保证中文字形在编辑器和打包后都正常</summary>
    public static class WorldLabel
    {
        private const int SortingOrder = 60;   // 高于角色精灵(10)与血条(28~31)
        private const float CanvasScale = 0.01f; // Canvas 逻辑像素 -> 世界米
        private const float DefaultWidth = 400f;
        private const float DefaultHeight = 80f;
        private static Font cachedFont;

        /// <summary>内置 Arial（LegacyRuntime.ttf，与 HUD 同源，已验证中文正常）</summary>
        public static Font Font
        {
            get
            {
                if (cachedFont == null)
                {
                    cachedFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                    if (cachedFont == null) cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                }
                return cachedFont;
            }
        }

        /// <summary>配置 UGUI Text 的统一溢出与字体策略</summary>
        private static void ApplyStyle(Text t, int fontSize, TextAnchor anchor, Color color)
        {
            t.font = Font;
            t.fontSize = fontSize;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.resizeTextForBestFit = false;
            t.alignment = anchor;
            t.color = color;
            t.raycastTarget = false;
        }

        /// <summary>
        /// 在 parent 下挂一个世界空间 Canvas + Text，返回 Text 供后续 SetText。
        /// localOffset 为相对 parent 的局部坐标；fontSize 34 配合 0.01 缩放视觉高度约 0.34 世界单位。
        /// </summary>
        public static Text Attach(Transform parent, Vector3 localOffset, string text, int fontSize, Color color,
            TextAnchor anchor = TextAnchor.MiddleCenter)
        {
            GameObject go = new GameObject("WorldLabel");
            go.transform.SetParent(parent, false);

            Text t = BuildWorldText(go, fontSize, anchor, color);
            t.text = text ?? string.Empty;
            go.transform.localPosition = localOffset;
            go.transform.localScale = new Vector3(CanvasScale, CanvasScale, CanvasScale);
            return t;
        }

        /// <summary>修改已有 WorldLabel 的文字内容</summary>
        public static void SetText(Text t, string s)
        {
            if (t != null) t.text = s ?? string.Empty;
        }

        /// <summary>在世界坐标 worldPos 生成一行上浮淡出的飘字，life 秒后自动销毁</summary>
        public static void SpawnFloat(Vector3 worldPos, string text, Color color, float life)
        {
            if (life <= 0f) life = 0.7f;
            GameObject go = new GameObject("WorldFloat");
            go.transform.position = worldPos;
            Text t = BuildWorldText(go, 34, TextAnchor.MiddleCenter, color);
            t.text = text ?? string.Empty;
            go.transform.localScale = new Vector3(CanvasScale, CanvasScale, CanvasScale);

            FloatEffect fx = go.AddComponent<FloatEffect>();
            fx.Init(life);
        }

        /// <summary>在 GameObject 上构建 WorldSpace Canvas + CanvasScaler + UGUI Text</summary>
        private static Text BuildWorldText(GameObject go, int fontSize, TextAnchor anchor, Color color)
        {
            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = SortingOrder;
            go.AddComponent<CanvasScaler>();

            RectTransform rt = go.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(DefaultWidth, DefaultHeight);
            // 按文字水平对齐设置 pivot：左对齐时锚在左边缘，右对齐时锚在右边缘，
            // 这样 localOffset 就是文字实际起点，不会因 400 宽 Canvas 的居中而偏移压到血条
            float pivotX = 0.5f;
            if (anchor == TextAnchor.MiddleLeft || anchor == TextAnchor.UpperLeft || anchor == TextAnchor.LowerLeft)
                pivotX = 0f;
            else if (anchor == TextAnchor.MiddleRight || anchor == TextAnchor.UpperRight || anchor == TextAnchor.LowerRight)
                pivotX = 1f;
            rt.pivot = new Vector2(pivotX, 0.5f);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);

            Text t = go.AddComponent<Text>();
            ApplyStyle(t, fontSize, anchor, color);
            return t;
        }

        /// <summary>飘字自管理：向上飘 0.5 米并淡出，到时必销毁</summary>
        private class FloatEffect : MonoBehaviour
        {
            private Text label;
            private float elapsed;
            private float life;
            private Vector3 startPos;
            private Color baseColor;

            public void Init(float duration)
            {
                label = GetComponent<Text>();
                life = Mathf.Max(0.05f, duration);
                elapsed = 0f;
                startPos = transform.position;
                if (label != null) baseColor = label.color;
            }

            private void Update()
            {
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / life);
                transform.position = startPos + new Vector3(0f, t * 0.5f, 0f);
                if (label != null)
                {
                    Color c = baseColor;
                    c.a = baseColor.a * (1f - t);
                    label.color = c;
                }
                if (t >= 1f) Destroy(gameObject);
            }
        }
    }
}
