// ============================================================================
// CoinField.cs —— 抢金币玩法的客户端表现（第 22 轮）
//
// 位置严格取服务端 CoinSync/CoinPickEvent 下发的 pos_x/pos_y，客户端不自行计算。
// 由 BattleHud 在初始化时 AddComponent 并传入 NetClient 引用，不改场景 .unity 文件。
// 金币外观：程序生成的黄色圆片（直径约 0.6 米），轻微上下浮动 + 缓慢自转，不引入图片资源。
// 收到 CoinPickEvent 时隐藏该金币并在原地飘「+10」；若拾取者是我方再额外提示一次。
// ============================================================================

using Game.Net;
using Game.Protocol;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>渲染服务端下发的 6 个金币点并处理拾取表现</summary>
    public class CoinField : MonoBehaviour
    {
        private struct CoinVis
        {
            public GameObject Go;
            public SpriteRenderer Sr;
            public Vector2 Pos;
            public float Phase;
            public bool Active;
        }

        private NetClient netClient;
        private CoinVis[] coins = new CoinVis[0];
        private float elapsed;
        private static Sprite cachedCircle;

        /// <summary>由 BattleHud 调用：传入现有 NetClient 并订阅 OnPacket</summary>
        public void Init(NetClient client)
        {
            netClient = client;
            if (netClient != null) netClient.OnPacket += HandlePacket;
        }

        private void OnDestroy()
        {
            if (netClient != null) netClient.OnPacket -= HandlePacket;
        }

        private void Update()
        {
            // 结算冻结时金币也定格（与 ArenaAmbient 第 19 轮同款）
            if (BattleFreeze.Frozen) return;
            elapsed += Time.deltaTime;
            for (int i = 0; i < coins.Length; i++)
            {
                if (!coins[i].Active || coins[i].Go == null) continue;
                float bob = Mathf.Sin(elapsed * 2.4f + coins[i].Phase) * 0.08f;
                coins[i].Go.transform.localPosition = new Vector3(coins[i].Pos.x, coins[i].Pos.y + bob, 0f);
                coins[i].Go.transform.localRotation = Quaternion.Euler(0f, 0f, elapsed * 45f + coins[i].Phase * 30f);
            }
        }

        private void HandlePacket(Packet packet)
        {
            if (packet == null) return;
            switch (packet.BodyCase)
            {
                case Packet.BodyOneofCase.CoinSync:
                    ApplyCoinSync(packet.CoinSync);
                    break;
                case Packet.BodyOneofCase.CoinPickEvent:
                    ApplyCoinPick(packet.CoinPickEvent);
                    break;
                default:
                    break;
            }
        }

        /// <summary>按服务端全量金币状态生成/更新金币物体（位置严格用 pos_x/pos_y）</summary>
        private void ApplyCoinSync(CoinSync sync)
        {
            if (sync == null) return;
            int count = sync.Coins.Count;
            if (coins.Length != count)
            {
                for (int i = 0; i < coins.Length; i++)
                    if (coins[i].Go != null) Destroy(coins[i].Go);
                coins = new CoinVis[count];
            }
            Sprite circle = GetCircleSprite();
            for (int i = 0; i < count; i++)
            {
                Coin c = sync.Coins[i];
                if (c.CoinId < 0 || c.CoinId >= count) continue;
                int idx = c.CoinId;
                if (coins[idx].Go == null)
                {
                    GameObject go = new GameObject("Coin_" + idx);
                    go.transform.SetParent(transform, false);
                    go.transform.localScale = new Vector3(0.6f, 0.6f, 1f); // 直径约 0.6 米
                    SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
                    sr.sprite = circle;
                    sr.color = new Color(1f, 0.82f, 0.20f, 1f);            // 亮黄金币
                    sr.sortingOrder = ArenaSortingOrder.Afterimage;         // 6，压在障碍与浮尘之上、角色之下
                    coins[idx] = new CoinVis
                    {
                        Go = go,
                        Sr = sr,
                        Pos = new Vector2(c.PosX, c.PosY),
                        Phase = idx * 1.1f,
                        Active = c.Active
                    };
                    go.transform.localPosition = new Vector3(c.PosX, c.PosY, 0f);
                }
                else
                {
                    coins[idx].Pos = new Vector2(c.PosX, c.PosY);
                    coins[idx].Active = c.Active;
                }
                coins[idx].Go.SetActive(c.Active);
            }
        }

        /// <summary>拾取：隐藏该金币、原地飘「+10」；若是我方拾取再额外提示一次</summary>
        private void ApplyCoinPick(CoinPickEvent ev)
        {
            if (ev == null) return;
            if (ev.CoinId >= 0 && ev.CoinId < coins.Length && coins[ev.CoinId].Go != null)
            {
                coins[ev.CoinId].Active = false;
                coins[ev.CoinId].Go.SetActive(false);
            }
            Vector3 pos = new Vector3(ev.PosX, ev.PosY, 0f);
            WorldLabel.SpawnFloat(pos + new Vector3(0f, 0.5f, 0f), "+" + ev.GainScore,
                new Color(1f, 0.85f, 0.25f, 1f), 0.8f);

            // 我方拾取：额外提示一次（金币分与总分）
            var combat = GetComponent<BattleCombatController>();
            if (combat != null && ev.PlayerId == combat.LocalPlayerId)
            {
                WorldLabel.SpawnFloat(pos + new Vector3(0f, 0.95f, 0f),
                    "金币 +" + ev.GainScore + " → " + ev.TotalScore,
                    new Color(1f, 0.95f, 0.45f, 1f), 1.0f);
                Debug.Log($"[金币] 我方拾取 coin={ev.CoinId} +{ev.GainScore} 总分={ev.TotalScore}");
            }
        }

        /// <summary>程序生成直径为 1 的黄色圆形 Sprite（无外部图片资源）</summary>
        private static Sprite GetCircleSprite()
        {
            if (cachedCircle != null) return cachedCircle;
            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = (size - 1) * 0.5f;
            float radius = size * 0.5f - 1f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - center, dy = y - center;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    if (r <= radius - 3f) pixels[y * size + x] = Color.white;
                    else if (r <= radius) pixels[y * size + x] = new Color(1f, 1f, 1f, 1f - (r - (radius - 3f)) / 3f);
                    else pixels[y * size + x] = new Color(0f, 0f, 0f, 0f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            cachedCircle = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), size);
            return cachedCircle;
        }
    }
}
