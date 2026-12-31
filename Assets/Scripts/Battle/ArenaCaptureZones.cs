// ============================================================================
// ArenaCaptureZones.cs —— 3 个占点能量柱的客户端表现
//
// 位置与服务端 ArenaWorld.ZONES 完全一致：
//   0=(-12,0) 移速+40%，1=(12,0) 攻速+30%，2=(0,-12) 每秒回血5
// 每根柱子 = 青色半透明环（半径 1.5m）+ 中心细光柱，做呼吸缩放。
// 占领进度由服务端 ZoneClaimEvent 驱动；站圈进度由本地坐标推算仅用于 HUD 提示，
// 真正是否占领成功以服务端广播为准。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>渲染 3 个占点能量柱：环 + 光柱 + 呼吸缩放</summary>
    public class ArenaCaptureZones : MonoBehaviour
    {
        private struct ZoneVis
        {
            public Transform Ring;
            public Transform Pillar;
            public Vector2 Center;
            public float Phase;
        }

        private readonly ZoneVis[] zones = new ZoneVis[3];
        private float elapsed;

        private void Awake()
        {
            // 与服务端 ArenaWorld.ZONES 一致
            Vector2[] centers = { new Vector2(-12f, 0f), new Vector2(12f, 0f), new Vector2(0f, -12f) };
            for (int i = 0; i < centers.Length; i++)
            {
                BuildZone(i, centers[i]);
            }
        }

        private void BuildZone(int index, Vector2 center)
        {
            GameObject root = new GameObject($"CaptureZone_{index}");
            root.transform.SetParent(transform, false);
            root.transform.localPosition = new Vector3(center.x, center.y, 0f);

            // 青色半透明环：用 fx_ring，直径 3m（半径 1.5m）
            GameObject ring = new GameObject("Ring");
            ring.transform.SetParent(root.transform, false);
            ring.transform.localScale = new Vector3(3f, 3f, 1f);
            SpriteRenderer ringSr = ring.AddComponent<SpriteRenderer>();
            ringSr.sprite = Resources.Load<Sprite>("Art/fx_ring");
            ringSr.color = new Color(0.35f, 1f, 1f, 0.45f);
            ringSr.sortingOrder = ArenaSortingOrder.Ring;

            // 中心细光柱：1x1 白像素，宽 0.18m、高 1.6m
            GameObject pillar = new GameObject("Pillar");
            pillar.transform.SetParent(root.transform, false);
            pillar.transform.localPosition = new Vector3(0f, 0.3f, 0f);
            pillar.transform.localScale = new Vector3(0.18f, 1.6f, 1f);
            SpriteRenderer pillarSr = pillar.AddComponent<SpriteRenderer>();
            pillarSr.sprite = GetPixelSprite();
            pillarSr.color = new Color(0.45f, 1f, 1f, 0.35f);
            pillarSr.sortingOrder = ArenaSortingOrder.Dust;

            zones[index] = new ZoneVis
            {
                Ring = ring.transform,
                Pillar = pillar.transform,
                Center = center,
                Phase = index * 1.5f
            };
        }

        private void Update()
        {
            // 第 20 轮：结算冻结时停止占点圈呼吸动画（与 ArenaAmbient 第 19 轮同款写法），
            // 保留当前帧画面，elapsed 不再累加，解冻后从原处继续
            if (BattleFreeze.Frozen) return;

            elapsed += Time.deltaTime;
            // 呼吸缩放 0.94~1.06，周期约 2 秒
            float mid = 1.0f, amp = 0.06f;
            for (int i = 0; i < zones.Length; i++)
            {
                float w = Mathf.Sin(elapsed * Mathf.PI + zones[i].Phase);
                float s = mid + amp * w;
                zones[i].Ring.localScale = new Vector3(3f * s, 3f * s, 1f);
                zones[i].Pillar.localScale = new Vector3(0.18f * s, 1.6f * (1f + amp * w * 0.5f), 1f);
            }
        }

        /// <summary>查询某世界坐标是否落在某个能量柱半径 1.5m 内，返回 zoneId（-1 表示不在任何圈）</summary>
        public static int ZoneAt(Vector2 worldPos)
        {
            Vector2[] centers = { new Vector2(-12f, 0f), new Vector2(12f, 0f), new Vector2(0f, -12f) };
            const float r2 = 1.5f * 1.5f;
            for (int i = 0; i < centers.Length; i++)
            {
                Vector2 d = worldPos - centers[i];
                if (d.sqrMagnitude <= r2) return i;
            }
            return -1;
        }

        private static Sprite cachedPixel;

        private static Sprite GetPixelSprite()
        {
            if (cachedPixel != null) return cachedPixel;
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            cachedPixel = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
            return cachedPixel;
        }
    }
}
