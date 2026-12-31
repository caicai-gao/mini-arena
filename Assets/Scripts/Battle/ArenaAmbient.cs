// ============================================================================
// ArenaAmbient.cs —— 竞技场氛围装饰（地面光圈 + 环境浮尘）
//
// 纯代码 + Resources/Art 贴图生成，挂在场景空物体上即可，无需手动摆对象：
//   * 地面光圈：中心 (0,0) 一个大号 fx_ring，四角 (±16,±16) 各一个中号，
//     均做 2 秒周期的呼吸缩放（0.98~1.06）；
//   * 环境浮尘：±18 范围内 40 个 1~3 像素淡青光点，正弦上下漂浮，
//     幅度 0.15、频率 0.3~0.8 随机、alpha 0.15~0.35。
//
// 所有对象都是本物体的子物体，随场景销毁，不产生泄漏。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>竞技场氛围：呼吸光圈与漂浮光点</summary>
    public class ArenaAmbient : MonoBehaviour
    {
        #region 光圈配置

        [Header("地面光圈")]
        [SerializeField] private float centerDiameter = 4f;   // 中心光圈直径（米），scale≈1.56
        [SerializeField] private float cornerDiameter = 3f;   // 四角光圈直径（米），scale≈1.17
        [SerializeField] private float cornerOffset = 16f;    // 四角距中心偏移
        [SerializeField] private float centerAlpha = 0.22f;
        [SerializeField] private float cornerAlpha = 0.15f;
        [SerializeField] private float breathPeriod = 2f;     // 呼吸周期（秒）
        [SerializeField] private float breathMin = 0.96f;     // 呼吸缩放 ±4%
        [SerializeField] private float breathMax = 1.04f;

        #endregion

        #region 浮尘配置

        [Header("环境浮尘")]
        [SerializeField] private int dustCount = 40;
        [SerializeField] private float dustArea = 18f;        // 生成范围 ±18
        [SerializeField] private float dustBobAmplitude = 0.15f;
        [SerializeField] private float dustFreqMin = 0.3f;
        [SerializeField] private float dustFreqMax = 0.8f;

        #endregion

        private struct RingItem
        {
            public Transform T;
            public float BaseScale;
            public float Phase;
        }

        private struct DustItem
        {
            public Transform T;
            public float BaseY;
            public float Freq;
            public float Phase;
        }

        private readonly RingItem[] rings = new RingItem[5];
        private readonly DustItem[] dusts = new DustItem[40];
        private int actualDustCount;
        private float elapsed;

        private void Awake()
        {
            BuildRings();
            BuildDusts();
        }

        private void Update()
        {
            // 第 19 轮：结算冻结时停止推进环境动画（光圈呼吸、浮尘漂浮），
            // 保留当前帧画面不隐藏；elapsed 不再累加，解冻后从停止处继续
            if (BattleFreeze.Frozen) return;

            elapsed += Time.deltaTime;

            // 呼吸缩放：sin 映射到 [breathMin, breathMax]，周期 breathPeriod
            float mid = (breathMin + breathMax) * 0.5f;
            float amp = (breathMax - breathMin) * 0.5f;
            for (int i = 0; i < rings.Length; i++)
            {
                // 每个光圈给一点相位差，呼吸更自然
                float w = Mathf.Sin(elapsed * (2f * Mathf.PI / breathPeriod) + rings[i].Phase);
                float s = rings[i].BaseScale * (mid + amp * w);
                rings[i].T.localScale = new Vector3(s, s, 1f);
            }

            // 浮尘正弦上下漂浮
            for (int i = 0; i < actualDustCount; i++)
            {
                DustItem d = dusts[i];
                Vector3 p = d.T.localPosition;
                p.y = d.BaseY + Mathf.Sin(elapsed * d.Freq * 2f * Mathf.PI + d.Phase) * dustBobAmplitude;
                d.T.localPosition = p;
            }
        }

        private void BuildRings()
        {
            Sprite ring = Resources.Load<Sprite>("Art/fx_ring");
            if (ring == null)
            {
                Debug.LogWarning("[ArenaAmbient] 未找到 Art/fx_ring，跳过地面光圈");
                return;
            }

            // [0] 中心大号，[1..4] 四角中号
            Vector2[] positions =
            {
                new Vector2(0f, 0f),
                new Vector2(-cornerOffset, cornerOffset),
                new Vector2(cornerOffset, cornerOffset),
                new Vector2(-cornerOffset, -cornerOffset),
                new Vector2(cornerOffset, -cornerOffset),
            };
            // 256px @ PPU100 = 2.56 米；scale = 目标直径 / 2.56（中心 4m≈1.56，四角 3m≈1.17）
            float spriteSize = ring.rect.size.x / ring.pixelsPerUnit;
            float[] diameters = { centerDiameter, cornerDiameter, cornerDiameter, cornerDiameter, cornerDiameter };
            float[] alphas = { centerAlpha, cornerAlpha, cornerAlpha, cornerAlpha, cornerAlpha };

            for (int i = 0; i < rings.Length; i++)
            {
                float baseScale = diameters[i] / spriteSize;

                GameObject go = new GameObject(i == 0 ? "CenterRing" : $"CornerRing_{i}");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(positions[i].x, positions[i].y, 0f);
                go.transform.localRotation = Quaternion.identity; // 绝不旋转
                go.transform.localScale = new Vector3(baseScale, baseScale, 1f); // 正圆等比

                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = ring;
                sr.drawMode = SpriteDrawMode.Simple; // 禁止 Tiled/Sliced 拉伸
                Color c = new Color(0.5f, 1f, 1f, alphas[i]); // 淡青光圈
                sr.color = c;
                sr.sortingOrder = ArenaSortingOrder.Ring;

                rings[i] = new RingItem { T = go.transform, BaseScale = baseScale, Phase = i * 1.2f };
            }
        }

        private void BuildDusts()
        {
            Sprite dot = GetDotSprite();
            if (dot == null) return;

            actualDustCount = Mathf.Min(dustCount, dusts.Length);
            for (int i = 0; i < actualDustCount; i++)
            {
                float x = Random.Range(-dustArea, dustArea);
                float y = Random.Range(-dustArea, dustArea);
                // 1~3 像素：sprite 为 1px@PPU100（0.01 米），scale 取 0.01~0.03
                float px = Random.Range(0.01f, 0.03f);

                GameObject go = new GameObject($"Dust_{i}");
                go.transform.SetParent(transform, false);
                go.transform.localPosition = new Vector3(x, y, 0f);
                go.transform.localScale = new Vector3(px, px, 1f);

                SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                sr.sprite = dot;
                sr.color = new Color(0.7f, 1f, 1f, Random.Range(0.15f, 0.35f)); // 淡青、alpha 0.15~0.35
                sr.sortingOrder = ArenaSortingOrder.Dust;

                dusts[i] = new DustItem
                {
                    T = go.transform,
                    BaseY = y,
                    Freq = Random.Range(dustFreqMin, dustFreqMax),
                    Phase = Random.Range(0f, 2f * Mathf.PI)
                };
            }
        }

        /// <summary>程序生成 1x1 白色像素 sprite（PPU 100，即 0.01 米）</summary>
        private static Sprite GetDotSprite()
        {
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 100f);
        }
    }
}
