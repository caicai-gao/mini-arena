// ============================================================================
// CameraVignette.cs —— 相机边缘暗角
//
// 用程序生成的径向渐变纹理（中心透明、边缘约 40% 黑）铺在相机视野上，
// 作为 Main Camera 的子物体渲染，sortingOrder 30（低于 OnGUI 绘制的 IMGUI 面板），
// 因此只压暗 2D 场景边缘，不会遮住调试面板。
//
// 随相机移动，始终贴合视野；纹理在 Awake 中生成一次并缓存，无泄漏。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>挂在 Main Camera 上，给画面四周加径向压暗</summary>
    [RequireComponent(typeof(Camera))]
    public class CameraVignette : MonoBehaviour
    {
        [Header("暗角参数")]
        [Tooltip("边缘最大黑度")]
        [SerializeField] private float edgeDarkness = 0.4f;
        [Tooltip("从多远的半径开始压暗（0=中心，1=边缘）")]
        [SerializeField] private float innerRadius = 0.45f;
        [Tooltip("暗角离相机的局部 Z（在场景内容之前、相机之前）")]
        [SerializeField] private float localZ = 2f;

        private void Awake()
        {
            Camera cam = GetComponent<Camera>();
            Sprite vignette = BuildRadialGradient(128, edgeDarkness, innerRadius);
            if (vignette == null) return;

            GameObject go = new GameObject("VignetteLayer");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 0f, localZ);

            // 尺寸覆盖正交视野（正交半高 * 2 为高，乘宽高比为宽），留一点余量
            float height = cam.orthographicSize * 2f * 1.05f;
            float width = height * Mathf.Max(1f, cam.aspect);
            go.transform.localScale = new Vector3(width, height, 1f);

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = vignette;
            sr.color = Color.white;
            sr.sortingOrder = ArenaSortingOrder.Vignette; // 30，IMGUI 面板在其之上
        }

        /// <summary>程序生成径向渐变纹理：中心 alpha=0，边缘平滑升到 edgeDarkness</summary>
        private static Sprite BuildRadialGradient(int size, float maxAlpha, float inner)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = (size - 1) * 0.5f;
            float maxDist = Mathf.Sqrt(center * center + center * center);

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center;
                    float dy = y - center;
                    float r = Mathf.Sqrt(dx * dx + dy * dy) / maxDist; // 0 中心 ~ 1 角
                    float t = Mathf.Clamp01((r - inner) / Mathf.Max(0.001f, 1f - inner));
                    t = t * t * (3f - 2f * t); // smoothstep，过渡更柔和
                    pixels[y * size + x] = new Color(0f, 0f, 0f, t * maxAlpha);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            tex.wrapMode = TextureWrapMode.Clamp;
            return Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
        }
    }
}
