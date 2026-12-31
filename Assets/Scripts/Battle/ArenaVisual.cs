// ============================================================================
// ArenaVisual.cs —— 竞技场地面网格与边界视觉（GL 绘制，零资源零拖拽）
//
// 为什么用 GL：
//   * OnDrawGizmos 只在编辑器 Scene 视图可见，Game 视图看不到，玩家体验不到；
//   * GL 在 OnRenderObject 中绘制，Game / Scene 视图都能看到，
//     且不需要贴图、材质文件或在 Inspector 手动连线，挂到 ArenaFloor 即生效。
//
// 场地边界必须与服务端权威边界一致，否则会出现“角色看似撞墙但服务端还能走”。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>挂在 ArenaFloor 上，绘制 1 米网格与 ±20 米高亮边界框</summary>
    public class ArenaVisual : MonoBehaviour
    {
        /// <summary>
        /// 竞技场半边长。必须与服务端 com.game.server.ArenaWorld.ARENA_HALF_SIZE 保持一致，
        /// 否则客户端看到的边界与服务端权威边界不重合。
        /// </summary>
        public const float ArenaHalfSize = 20f;

        [Header("网格")]
        [SerializeField] private float gridStep = 1f; // 1 米间隔
        // 排序约定见 ArenaSortingOrder.Grid = -19（GL 绘制位于地面之上、围墙之下；地面 -20，围墙 -5）
        [SerializeField] private Color gridColor = new Color(0.45f, 0.55f, 0.65f, 0.06f); // 淡到几乎不抢戏

        [Header("边界")]
        [SerializeField] private Color borderColor = new Color(0.35f, 0.95f, 1f, 0.95f);
        [SerializeField] private float borderThickness = 0.18f; // 加粗：用更多层偏移模拟粗线

        private Material lineMaterial;

        private void OnEnable()
        {
            // Hidden/Internal-Colored 是 Unity 内置着色器，支持顶点色，无需外部资源
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null)
            {
                Debug.LogWarning("[ArenaVisual] 未找到内置着色器 Hidden/Internal-Colored，网格不显示");
                return;
            }

            lineMaterial = new Material(shader);
            lineMaterial.hideFlags = HideFlags.HideAndDontSave;
            lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            lineMaterial.SetInt("_ZWrite", 0);
            // 关闭深度测试，保证网格画在地面 Sprite 之上（地面与角色同在 z=0 平面）
            lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }

        private void OnDisable()
        {
            if (lineMaterial != null)
            {
                Destroy(lineMaterial);
                lineMaterial = null;
            }
        }

        /// <summary>每帧在普通渲染之后执行，绘制网格与边界</summary>
        private void OnRenderObject()
        {
            if (lineMaterial == null) return;

            lineMaterial.SetPass(0);
            GL.PushMatrix();
            const float z = -0.02f;
            DrawGrid(z);
            DrawBorder(z);
            GL.PopMatrix();
        }

        /// <summary>绘制 1 米间隔的网格线，覆盖 [-20, 20] 的整个场地</summary>
        private void DrawGrid(float z)
        {
            GL.Begin(GL.LINES);
            GL.Color(gridColor);

            float half = ArenaHalfSize;
            for (float x = -half; x <= half + 0.0001f; x += gridStep)
            {
                GL.Vertex3(x, -half, z);
                GL.Vertex3(x, half, z);
            }
            for (float y = -half; y <= half + 0.0001f; y += gridStep)
            {
                GL.Vertex3(-half, y, z);
                GL.Vertex3(half, y, z);
            }

            GL.End();
        }

        /// <summary>绘制 ±20 米边界框：多次微小偏移叠加，使 1px 的 GL 线成为更亮更粗的边框</summary>
        private void DrawBorder(float z)
        {
            GL.Begin(GL.LINES);
            GL.Color(borderColor);

            for (int i = -5; i <= 5; i++)
            {
                float e = ArenaHalfSize + i * (borderThickness * 0.25f);
                GL.Vertex3(-e, -e, z); GL.Vertex3(e, -e, z); // 下
                GL.Vertex3(e, -e, z);  GL.Vertex3(e, e, z);  // 右
                GL.Vertex3(e, e, z);   GL.Vertex3(-e, e, z); // 上
                GL.Vertex3(-e, e, z);  GL.Vertex3(-e, -e, z); // 左
            }

            GL.End();
        }
    }
}
