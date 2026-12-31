// ============================================================================
// PlayerEntity.cs —— 单个玩家实体的表现与平滑插值
//
// 服务端权威模型下，本组件从不自行计算或推进位置：
//   * 每次收到服务端 PlayerPositionBroadcast，调用 PushSnapshot 记录一份权威快照；
//   * Tick 中用「快照缓冲 + 插值延迟」在两份快照之间做线性插值，
//     渲染时刻落后于最新快照一个固定延迟，从而吸收网络抖动与到达间隔不均，
//     避免直接把 transform 瞬移到最新坐标造成的抖动/回拉。
//
// 为什么用本地到达时间而不是服务端时间戳做插值：
//   客户端与服务端时钟不同步，直接比较 server_time 会引入时钟偏差；
//   用 Time.realtimeSinceStartup 记录每份快照的本地到达时刻，只需单机时钟即可，
//   稳定且无需额外校时协议。
// ============================================================================

using System.Collections;
using System.Collections.Generic;
using Game.Room;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Battle
{
    /// <summary>挂在玩家预制体上的实体脚本：负责把服务端快照平滑地表现为可见位置</summary>
    public class PlayerEntity : MonoBehaviour
    {
        #region 快照结构

        private struct Snapshot
        {
            public Vector3 Position;  // 服务端权威坐标（映射到 Unity 世界坐标）
            public float Facing;      // 朝向角度（弧度）
            public float ArriveTime;  // 本地到达时刻（Time.realtimeSinceStartup）
        }

        #endregion

        #region 公开属性

        /// <summary>玩家 ID（与 LoginRsp.player_id 对应）</summary>
        public long PlayerId { get; private set; }

        /// <summary>是否为本地玩家（用于区分高亮、相机跟随、更小的插值延迟）</summary>
        public bool IsLocal { get; private set; }

        /// <summary>当前显示位置（插值后的结果，仅供渲染/相机使用，不回写服务端）</summary>
        public Vector3 DisplayPosition => transform.position;

        /// <summary>服务端权威战斗状态（全部来自 PlayerPositionBroadcast）</summary>
        public int Hp { get; private set; } = 100;
        public int MaxHp { get; private set; } = 100;
        public bool Alive { get; private set; } = true;
        public int Score { get; private set; } = 0;
        public int ClassId { get; private set; } = 1;
        /// <summary>当前朝向（弧度，来自服务端广播），攻击时上报给服务端</summary>
        public float Facing => currentFacing;

        #endregion

        #region 昵称、美术资源与阴影

        // Art 目录下的角色贴图，按 playerId % 5 对应五种颜色（Resources.Load<Sprite> 路径）
        private static readonly string[] PlayerSpritePaths =
        {
            "Art/player_cyan",
            "Art/player_red",
            "Art/player_green",
            "Art/player_yellow",
            "Art/player_purple",
        };

        // 与 5 张贴图一一对应的阵营色，用于朝向箭头与辉光轮廓
        private static readonly Color[] TeamColors =
        {
            new Color(0.35f, 0.85f, 1.00f, 1f), // 青
            new Color(1.00f, 0.42f, 0.42f, 1f), // 红
            new Color(0.55f, 0.85f, 0.48f, 1f), // 绿
            new Color(0.98f, 0.78f, 0.30f, 1f), // 黄
            new Color(0.85f, 0.50f, 0.95f, 1f), // 紫
        };

        private static Sprite cachedArrowSprite; // 程序生成的三角箭头，所有实体复用
        private Text nameText;                 // 头顶昵称（WorldLabel，随角色一起移动）
        private SpriteRenderer spriteRenderer; // 角色主体
        private SpriteRenderer shadowRenderer; // 脚下软阴影（Shadow 子物体）
        private SpriteRenderer glowRenderer;   // 同 sprite 放大 1.12 倍的辉光轮廓
        private SpriteRenderer arrowRenderer;  // 指向 facing 的朝向箭头
        private AttackIndicator indicator;     // 脚下常驻 150° 青色扇形朝向指示器
        private float hitFlashTimer;           // 受击闪白倒计时（0.08 秒，叠白再 tween 回原色）
        private Color hitFlashBaseColor = Color.white; // 闪白前的角色原色
        private float remoteFacing;            // 远端/bot 由连续两帧位置差推算的朝向（弧度）
        private bool hasRemoteFacing;
        private SpriteRenderer hpFillRenderer; // 血条前景（亮绿，按血量比例缩放）
        private Text hpText;                   // 血条右侧 "75/100" 数字（WorldLabel）
        private GameObject healthBarRoot;      // 血条独立根（世界坐标，不受父缩放影响）
        private SpriteRenderer buffAuraRenderer; // buff 光环（对应色，随 buff_flags 显示）
        private SpriteRenderer shieldRenderer; // 坦克护盾金色球壳
        private float claimFlashTimer;         // 占领成功瞬间闪光倒计时
        private Color teamColor = Color.white; // 当前玩家的阵营色
        private Sprite fallbackSprite;         // 贴图加载失败时回退的原纯色 sprite
        private Color fallbackColor;           // 回退时使用的原纯色 tint
        private float lastTickX;               // 上一帧的 X，用于远端玩家按位置差判断左右朝向
        private bool hasLastTickX;
        private float currentFacing;           // 当前朝向（弧度），驱动箭头旋转

        #endregion

        #region 操作手感：残影与行走浮动

        private const float AfterimageInterval = 0.12f; // 移动时残影生成间隔（秒）
        private const float AfterimageDuration = 0.35f; // 残影淡出时长（秒）
        private const float AfterimageAlpha = 0.35f;    // 残影初始透明度
        private const int MaxAfterimages = 6;           // 同时存在的残影上限，防止堆积
        private const float BobAmplitude = 0.03f;       // 行走上下浮动幅度（米）
        private const float BobFrequency = 10f;         // 行走浮动频率
        private const float MoveSpeedEpsilon = 0.3f;    // 低于此速度（米/秒）视为静止

        // 所有玩家共享的活跃残影列表，用于硬性限制同时最多 6 个
        private static readonly List<AfterimageEffect> liveAfterimages = new List<AfterimageEffect>();

        private float afterimageTimer;
        private float bobTime;
        private float bobOffset;        // 当前浮动偏移，叠加在权威 Y 之上，绝不覆盖它
        private Vector3 lastRenderPos;  // 不含浮动的基准位置
        private bool hasLastRenderPos;
        private bool isMoving;

        /// <summary>自管理残影：靠自身 Update 淡出销毁，不依赖 PlayerEntity 协程</summary>
        private class AfterimageEffect : MonoBehaviour
        {
            private SpriteRenderer sr;
            private float duration;
            private float startAlpha;
            private float elapsed;

            public void Init(Sprite sprite, bool flipX, Vector3 scale, float dur, float alpha, int order)
            {
                sr = GetComponent<SpriteRenderer>();
                sr.sprite = sprite;
                sr.flipX = flipX;
                sr.color = new Color(1f, 1f, 1f, alpha);
                sr.sortingOrder = order;
                transform.localScale = scale;
                duration = dur;
                startAlpha = alpha;
                elapsed = 0f;
            }

            private void Update()
            {
                elapsed += Time.deltaTime;
                float a = startAlpha * (1f - Mathf.Clamp01(elapsed / duration));
                sr.color = new Color(1f, 1f, 1f, a);
                if (elapsed >= duration) Destroy(gameObject); // 0.35 秒必销毁
            }

            private void OnDestroy()
            {
                liveAfterimages.Remove(this);
            }
        }

        #endregion

        #region 插值参数

        private float interpolationDelay; // 插值延迟（秒）：越大越平滑，本地玩家应设小
        private float teleportThreshold;  // 瞬移阈值：位置差超过该值直接吸附，避免长距离拉丝
        private int maxSnapshots;         // 快照缓冲上限，防止异常情况下无界增长

        private readonly List<Snapshot> snapshots = new List<Snapshot>();
        private bool initialized;

        #endregion

        /// <summary>
        /// 从对象池取出或首次创建时调用，初始化身份与插值参数。
        /// </summary>
        public void Initialize(long playerId, bool isLocal,
                               float interpolationDelay, float teleportThreshold, int maxSnapshots = 16)
        {
            PlayerId = playerId;
            IsLocal = isLocal;
            this.interpolationDelay = Mathf.Max(0f, interpolationDelay);
            this.teleportThreshold = Mathf.Max(0f, teleportThreshold);
            this.maxSnapshots = Mathf.Max(2, maxSnapshots);
            initialized = true;

            ClearSnapshots();
            ApplyAppearance();
        }

        /// <summary>
        /// 根据 playerId 刷新外观：角色贴图、脚下阴影、头顶昵称。
        /// 从对象池复用时会重新调用 Initialize，因此每次都会刷新，避免残留上一个玩家的资源。
        /// </summary>
        private void ApplyAppearance()
        {
            if (spriteRenderer == null)
            {
                spriteRenderer = GetComponent<SpriteRenderer>();
                // 首次记录预制体自带的纯色 sprite 与 tint，仅供贴图加载失败时回退
                if (spriteRenderer != null)
                {
                    fallbackSprite = spriteRenderer.sprite;
                    fallbackColor = spriteRenderer.color;
                }
            }

            // 1. 角色换皮：按职业映射（1战士红 2刺客紫 3法师青 4坦克黄）；bot 走默认战士红
            ApplyClass(ClassId);

            // 2. 脚下软阴影
            EnsureShadow();

            // 3. 辉光轮廓、朝向箭头与脚下常驻扇形指示器
            EnsureGlow();
            EnsureArrow();
            EnsureIndicator();

            // 4. 头顶血条（深红底 + 绿色前景）
            EnsureHealthBar();

            // 5. 头顶昵称：从 RoomManager 按 playerId 查询；本地玩家追加“（我）”
            EnsureNameLabel();
            RefreshName();
        }

        /// <summary>
        /// 按职业切换贴图与阵营色：1战士红 2刺客紫 3法师青 4坦克黄。
        /// 职业变化时同步刷新辉光轮廓色（若已创建）。
        /// </summary>
        public void ApplyClass(int classId)
        {
            ClassId = classId;
            // 贴图索引：战士1=红、刺客4=紫、法师0=青、坦克3=黄
            int spriteIdx = 1;
            int colorIdx = 1;
            switch (classId)
            {
                case 2: spriteIdx = 4; colorIdx = 4; break; // 刺客 紫
                case 3: spriteIdx = 0; colorIdx = 0; break; // 法师 青
                case 4: spriteIdx = 3; colorIdx = 3; break; // 坦克 黄
                default: spriteIdx = 1; colorIdx = 1; break; // 战士 红
            }
            teamColor = TeamColors[colorIdx];
            if (spriteRenderer == null) spriteRenderer = GetComponent<SpriteRenderer>();
            if (spriteRenderer != null)
            {
                if (fallbackSprite == null) { fallbackSprite = spriteRenderer.sprite; fallbackColor = spriteRenderer.color; }
                Sprite art = Resources.Load<Sprite>(PlayerSpritePaths[spriteIdx]);
                if (art != null)
                {
                    spriteRenderer.sprite = art;
                    Color c = Color.white;
                    c.a = Alive ? 1f : 0.35f;
                    spriteRenderer.color = c;
                }
                else
                {
                    if (fallbackSprite != null) spriteRenderer.sprite = fallbackSprite;
                    spriteRenderer.color = fallbackColor;
                }
                transform.localScale = new Vector3(1.15f, 1.15f, 1f);
                spriteRenderer.sortingOrder = ArenaSortingOrder.Player;
            }
            if (glowRenderer != null)
            {
                Color gc = teamColor;
                gc.a = Alive ? 0.35f : 0.1f;
                glowRenderer.color = gc;
            }
        }

        /// <summary>坦克护盾：开启时角色外圈显示半透明金色球壳，关闭时隐藏</summary>
        public void SetShield(bool active)
        {
            if (active) EnsureShield();
            if (shieldRenderer != null) shieldRenderer.enabled = active;
        }

        private void EnsureShield()
        {
            if (shieldRenderer != null) return;
            Transform existing = transform.Find("ShieldShell");
            GameObject go = existing != null ? existing.gameObject : new GameObject("ShieldShell");
            if (existing == null) go.transform.SetParent(transform, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = new Vector3(2.4f, 2.4f, 1f); // 包住角色
            shieldRenderer = go.GetComponent<SpriteRenderer>();
            if (shieldRenderer == null) shieldRenderer = go.AddComponent<SpriteRenderer>();
            shieldRenderer.sprite = GetShieldSprite();
            shieldRenderer.color = new Color(1f, 0.82f, 0.25f, 0.35f); // 半透明金色
            shieldRenderer.sortingOrder = ArenaSortingOrder.Glow + 1;   // 10，压在角色之上形成球壳
            shieldRenderer.enabled = false;
        }

        private static Sprite cachedShieldSprite;

        /// <summary>程序生成柔和圆盘作为护盾球壳（128x128，PPU=64 得 2 米直径）</summary>
        private static Sprite GetShieldSprite()
        {
            if (cachedShieldSprite != null) return cachedShieldSprite;
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float c = size * 0.5f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float r = Mathf.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c)) / c;
                    // 中间淡、外缘亮，形成球壳感
                    float a = r <= 1f ? Mathf.Lerp(0.25f, 0.9f, r * r) : 0f;
                    pixels[y * size + x] = new Color(1f, 1f, 1f, a);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            cachedShieldSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f), 64f);
            return cachedShieldSprite;
        }

        /// <summary>应用服务端权威战斗状态：更新血条、死亡半透明</summary>
        public void ApplyCombatState(int hp, int maxHp, bool alive, int score)
        {
            Hp = hp;
            MaxHp = Mathf.Max(1, maxHp);
            Alive = alive;
            Score = score;

            // 血条前景按血量比例缩放并左对齐（底条宽 1.2、高 0.18，左端固定在 -0.6）
            if (hpFillRenderer != null)
            {
                float ratio = Mathf.Clamp01((float)Hp / MaxHp);
                hpFillRenderer.transform.localScale = new Vector3(Mathf.Max(0.001f, 1.2f * ratio), 0.18f, 1f);
                hpFillRenderer.transform.localPosition = new Vector3(-0.6f * (1f - ratio), 0f, 0f);
            }
            WorldLabel.SetText(hpText, $"{Hp}/{MaxHp}");

            // 死亡时角色本体 alpha 0.35，复活恢复
            if (spriteRenderer != null)
            {
                Color c = spriteRenderer.color;
                c.a = alive ? 1f : 0.35f;
                spriteRenderer.color = c;
            }
            if (glowRenderer != null)
            {
                Color gc = teamColor;
                gc.a = alive ? 0.35f : 0.1f;
                glowRenderer.color = gc;
            }
        }

        /// <summary>
        /// 按服务端 buff_flags 位掩码更新角色身上的 buff 光环：
        /// bit0 移速=青、bit1 攻速=橙、bit2 回血=绿、bit3 减速=紫；flags=0 隐藏。
        /// 光环持续时长完全由服务端 buff 列表决定，客户端不自行计时。
        /// </summary>
        public void ApplyBuffFlags(int flags)
        {
            if (flags == 0)
            {
                if (buffAuraRenderer != null) buffAuraRenderer.enabled = false;
                return;
            }

            EnsureBuffAura();
            Color aura = Color.cyan;
            if ((flags & 4) != 0) aura = new Color(0.3f, 1f, 0.4f, 1f);       // 回血 绿
            else if ((flags & 2) != 0) aura = new Color(1f, 0.62f, 0.25f, 1f); // 攻速 橙
            else if ((flags & 8) != 0) aura = new Color(0.85f, 0.5f, 1f, 1f);  // 减速 紫
            else if ((flags & 1) != 0) aura = new Color(0.35f, 1f, 1f, 1f);    // 移速 青

            if (claimFlashTimer > 0f) aura = Color.Lerp(aura, Color.white, 0.6f); // 占领瞬间闪一下
            aura.a = 0.65f;
            buffAuraRenderer.color = aura;
            buffAuraRenderer.enabled = true;
        }

        /// <summary>占点成功时触发光环闪光（0.35 秒）</summary>
        public void FlashZoneClaim(int zoneId, int buffType)
        {
            claimFlashTimer = 0.35f;
            EnsureBuffAura();
            Color c = buffType == 1 ? new Color(0.35f, 1f, 1f, 0.85f)
                    : buffType == 2 ? new Color(1f, 0.62f, 0.25f, 0.85f)
                    : new Color(0.3f, 1f, 0.4f, 0.85f);
            buffAuraRenderer.color = c;
            buffAuraRenderer.enabled = true;
        }

        private void EnsureBuffAura()
        {
            if (buffAuraRenderer != null) return;
            Transform existing = transform.Find("BuffAura");
            GameObject go = existing != null ? existing.gameObject : new GameObject("BuffAura");
            if (existing == null) go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, 0f, 0f);
            go.transform.localScale = new Vector3(2.2f, 2.2f, 1f); // 比角色略大，形成光环
            buffAuraRenderer = go.GetComponent<SpriteRenderer>();
            if (buffAuraRenderer == null) buffAuraRenderer = go.AddComponent<SpriteRenderer>();
            buffAuraRenderer.sprite = Resources.Load<Sprite>("Art/fx_ring");
            buffAuraRenderer.sortingOrder = ArenaSortingOrder.Dust; // 5，在角色之下
            buffAuraRenderer.enabled = false;
        }

        /// <summary>飘字文案配色规范</summary>
        private static readonly Color FloatWhite = new Color(1f, 1f, 1f, 1f);      // 普通命中
        private static readonly Color FloatCrit = new Color(1f, 0.69f, 0.13f, 1f);  // 重击/暴击 #FFB020
        private static readonly Color FloatMiss = new Color(0.60f, 0.63f, 0.65f, 1f); // 未命中 #9AA0A6
        private static readonly Color FloatHurt = new Color(1f, 0.32f, 0.32f, 1f);  // 自己受击 #FF5252

        /// <summary>命中飘字：普通 "-{伤害}" 白色；重击/暴击 "暴击 -{伤害}" 橙黄 #FFB020</summary>
        public void ShowDamageText(int damage, bool crit = false)
        {
            WorldLabel.SpawnFloat(transform.position + new Vector3(0f, 1.55f, 0f),
                crit ? "暴击 -" + damage : "-" + damage,
                crit ? FloatCrit : FloatWhite, 0.7f);
        }

        /// <summary>自己受击飘字："-{伤害}" 红色 #FF5252 出现在自己头顶</summary>
        public void ShowSelfHurtText(int damage)
        {
            WorldLabel.SpawnFloat(transform.position + new Vector3(0f, 1.55f, 0f),
                "-" + damage, FloatHurt, 0.7f);
        }

        /// <summary>空挥/未命中飘字："未命中" 灰色 #9AA0A6</summary>
        public void ShowMissText()
        {
            WorldLabel.SpawnFloat(transform.position + new Vector3(0f, 1.55f, 0f),
                "未命中", FloatMiss, 0.7f);
        }

        /// <summary>同 sprite 放大 1.12 倍的阵营色辉光轮廓（sortingOrder 9，压在角色之下）</summary>
        private void EnsureGlow()
        {
            if (glowRenderer != null) return;

            Transform existing = transform.Find("Glow");
            GameObject glowGo = existing != null ? existing.gameObject : new GameObject("Glow");
            if (existing == null) glowGo.transform.SetParent(transform, false);

            glowGo.transform.localPosition = new Vector3(0f, 0f, 0f);
            glowGo.transform.localScale = new Vector3(1.12f, 1.12f, 1f);

            glowRenderer = glowGo.GetComponent<SpriteRenderer>();
            if (glowRenderer == null) glowRenderer = glowGo.AddComponent<SpriteRenderer>();

            glowRenderer.sprite = spriteRenderer != null ? spriteRenderer.sprite : null;
            Color c = teamColor;
            c.a = 0.35f;
            glowRenderer.color = c;
            glowRenderer.flipX = spriteRenderer != null && spriteRenderer.flipX;
            glowRenderer.sortingOrder = ArenaSortingOrder.Glow;
        }

        /// <summary>按需创建脚下常驻朝向扇形指示器（A1：半径1.6、张角150°、alpha0.30、order25）</summary>
        private void EnsureIndicator()
        {
            if (indicator != null) return;
            Transform existing = transform.Find("AttackIndicator");
            GameObject go = existing != null ? existing.gameObject : new GameObject("AttackIndicator");
            if (existing == null) go.transform.SetParent(transform, false);
            indicator = go.GetComponent<AttackIndicator>();
            if (indicator == null) indicator = go.AddComponent<AttackIndicator>();
        }

        /// <summary>本地玩家用 ClientLocalFacing 驱动指示器朝向（A2）</summary>
        public void SetLocalIndicatorFacing(float facingRad)
        {
            if (indicator != null) indicator.SetFacing(facingRad);
        }

        /// <summary>按 J 且冷却就绪时：指示器提亮放大 0.12 秒（A3）</summary>
        public void PulseAttackIndicator()
        {
            if (indicator != null) indicator.PulseAttack();
        }

        /// <summary>蓄力中：指示器变黄并微微收缩</summary>
        public void SetCharging(bool value)
        {
            if (indicator != null) indicator.SetCharging(value);
        }

        /// <summary>重击前摇 0.25 秒倒计时弧</summary>
        public void StartHeavyWindup(float duration)
        {
            if (indicator != null) indicator.StartHeavyWindup(duration);
        }

        /// <summary>受击整体闪白 0.08 秒：叠白再 tween 回原色，不改任何数值</summary>
        public void FlashWhite()
        {
            if (spriteRenderer == null) return;
            hitFlashBaseColor = spriteRenderer.color;
            hitFlashTimer = 0.08f;
            Color c = Color.Lerp(hitFlashBaseColor, Color.white, 1f);
            c.a = Alive ? 1f : 0.35f;
            spriteRenderer.color = c;
        }

        /// <summary>指向 facing 的三角形朝向箭头（阵营色 alpha 0.9，sortingOrder 7）</summary>
        private void EnsureArrow()
        {
            if (arrowRenderer != null) return;

            Transform existing = transform.Find("FacingArrow");
            GameObject arrowGo = existing != null ? existing.gameObject : new GameObject("FacingArrow");
            if (existing == null) arrowGo.transform.SetParent(transform, false);

            arrowGo.transform.localPosition = new Vector3(0f, 0f, -0.005f);
            arrowGo.transform.localScale = Vector3.one;

            arrowRenderer = arrowGo.GetComponent<SpriteRenderer>();
            if (arrowRenderer == null) arrowRenderer = arrowGo.AddComponent<SpriteRenderer>();

            arrowRenderer.sprite = GetArrowSprite();
            Color c = teamColor;
            c.a = 0.9f;
            arrowRenderer.color = c;
            arrowRenderer.sortingOrder = ArenaSortingOrder.Arrow;
        }

        /// <summary>
        /// 头顶血条（三层纯色像素矩形 + 右侧血量数字）：
        ///   描边 1.3×0.26 纯黑(0.85) order28 -> 底条 1.2×0.18 深红 order29 -> 前景 1.2×0.18 亮绿 order30
        /// 血条根是【独立世界物体】，不挂到缩放 1.15 的角色根节点下，
        /// 每帧在 Tick 中同步到角色上方 0.95 米，彻底避免父缩放 inv 抵消两次导致血条偏低。
        /// 角色贴图半高约 0.575 米，血条底边 = 0.95 - 0.13 = 0.82 米，稳稳在角色头顶之上。
        /// </summary>
        private void EnsureHealthBar()
        {
            if (hpFillRenderer != null) return;

            healthBarRoot = new GameObject("HealthBar_" + PlayerId);
            healthBarRoot.transform.localScale = Vector3.one; // 世界尺度，绝不乘父缩放
            Transform barGo = healthBarRoot.transform;
            SyncHealthBarPosition();

            Sprite pixel = GetWhitePixelSprite();

            MakeBarLayer(barGo, "Border", pixel,
                new Vector3(1.3f, 0.26f, 1f), new Color(0f, 0f, 0f, 0.85f), 28);
            MakeBarLayer(barGo, "Bg", pixel,
                new Vector3(1.2f, 0.18f, 1f), new Color(0.45f, 0.06f, 0.08f, 1f), 29);

            GameObject fill = GetOrCreateChild(barGo, "Fill");
            fill.transform.localPosition = Vector3.zero;
            fill.transform.localScale = new Vector3(1.2f, 0.18f, 1f);
            hpFillRenderer = fill.GetComponent<SpriteRenderer>();
            if (hpFillRenderer == null) hpFillRenderer = fill.AddComponent<SpriteRenderer>();
            hpFillRenderer.sprite = pixel;
            hpFillRenderer.color = new Color(0.3f, 1f, 0.4f, 1f); // 亮绿
            hpFillRenderer.sortingOrder = 30;

            // 血条右侧 "75/100" 数字（WorldLabel，UGUI 内置 Arial，左对齐，sortingOrder 60）
            hpText = WorldLabel.Attach(barGo, new Vector3(0.85f, 0f, -0.01f),
                $"{Hp}/{MaxHp}", 22, Color.white, TextAnchor.MiddleLeft);

            // 立即按当前血量刷新一次
            ApplyCombatState(Hp, MaxHp, Alive, Score);
        }

        /// <summary>把世界空间血条根同步到角色上方 0.95 米（每帧调用）</summary>
        private void SyncHealthBarPosition()
        {
            if (healthBarRoot != null)
            {
                healthBarRoot.transform.position = transform.position + new Vector3(0f, 0.95f, 0f);
            }
        }

        private static GameObject GetOrCreateChild(Transform parent, string name)
        {
            Transform t = parent.Find(name);
            if (t != null) return t.gameObject;
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        private static SpriteRenderer MakeBarLayer(Transform parent, string name, Sprite pixel,
                                                   Vector3 scale, Color color, int order)
        {
            GameObject go = GetOrCreateChild(parent, name);
            go.transform.localPosition = Vector3.zero;
            go.transform.localScale = scale;
            SpriteRenderer sr = go.GetComponent<SpriteRenderer>();
            if (sr == null) sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = pixel;
            sr.color = color;
            sr.sortingOrder = order;
            return sr;
        }

        private static Sprite cachedWhitePixel;

        /// <summary>
        /// 程序生成 1x1 白色像素 sprite，PPU=1（1 像素 = 1 世界米），
        /// 于是各层 localScale 直接等于世界米数，例如 (1.2, 0.18) 就是 1.2x0.18 米。
        /// 注意：若用 PPU=100，1 像素仅 0.01 米，血条会小到看不见——这正是原 bug 的根因。
        /// </summary>
        private static Sprite GetWhitePixelSprite()
        {
            if (cachedWhitePixel != null) return cachedWhitePixel;
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            cachedWhitePixel = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
            return cachedWhitePixel;
        }

        /// <summary>程序生成一个指向 +X 的等腰三角箭头，缓存共享</summary>
        private static Sprite GetArrowSprite()
        {
            if (cachedArrowSprite != null) return cachedArrowSprite;

            const int size = 64;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // 尖端在 x=size-1，底边在 x=size/4，随 x 增大半高线性收窄
                    float nx = (float)x / (size - 1);
                    float halfH = Mathf.Clamp01((1f - nx) * 0.75f) * 0.5f;
                    float ny = Mathf.Abs((float)y / (size - 1) - 0.5f);
                    pixels[y * size + x] = ny <= halfH ? Color.white : new Color(0f, 0f, 0f, 0f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            cachedArrowSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size), new Vector2(0.55f, 0.5f), 100f);
            return cachedArrowSprite;
        }

        /// <summary>按需创建脚下 Shadow 子物体（不依赖 Canvas，无需拖拽）</summary>
        private void EnsureShadow()
        {
            if (shadowRenderer != null) return;

            Transform existing = transform.Find("Shadow");
            GameObject shadowGo = existing != null ? existing.gameObject : new GameObject("Shadow");
            if (existing == null) shadowGo.transform.SetParent(transform, false);

            shadowGo.transform.localPosition = new Vector3(0f, -0.28f, 0f);
            shadowGo.transform.localScale = new Vector3(0.8f, 0.8f, 1f);

            shadowRenderer = shadowGo.GetComponent<SpriteRenderer>();
            if (shadowRenderer == null) shadowRenderer = shadowGo.AddComponent<SpriteRenderer>();

            shadowRenderer.sprite = Resources.Load<Sprite>("Art/shadow");
            shadowRenderer.color = new Color(0f, 0f, 0f, 0.45f); // 黑色半透明
            shadowRenderer.sortingOrder = ArenaSortingOrder.Shadow; // 阴影 8，压在角色（10）下方
        }

        /// <summary>按需创建头顶昵称（WorldLabel，UGUI 内置 Arial，根治打包后中文方块）</summary>
        private void EnsureNameLabel()
        {
            if (nameText != null) return;
            // 角色上方 1.25 米，避免与 0.95 米处的血条重叠
            // 统一 26 号：本地玩家与训练机昵称字号一致
            nameText = WorldLabel.Attach(transform, new Vector3(0f, 1.25f, -0.01f),
                string.Empty, 26, Color.white, TextAnchor.MiddleCenter);
        }

        private static RoomManager FindRoomManager()
        {
            return FindObjectOfType<RoomManager>();
        }

        /// <summary>与服务端 Bot.BOT_ID_START 对应：>= 90000 视为 AI 训练机</summary>
        private static bool IsBotId(long playerId) => playerId >= 90000;

        /// <summary>回收到对象池前清理状态，避免下次复用时残留旧快照</summary>
        public void Reset()
        {
            initialized = false;
            hasLastTickX = false;
            hasLastRenderPos = false;
            isMoving = false;
            afterimageTimer = 0f;
            bobTime = 0f;
            bobOffset = 0f;
            Hp = 100;
            MaxHp = 100;
            Alive = true;
            Score = 0;
            claimFlashTimer = 0f;
            hitFlashTimer = 0f;
            hasRemoteFacing = false;
            ClassId = 1;
            if (shieldRenderer != null) shieldRenderer.enabled = false;
            if (buffAuraRenderer != null) buffAuraRenderer.enabled = false;
            if (healthBarRoot != null)
            {
                Destroy(healthBarRoot);
                healthBarRoot = null;
            }
            hpFillRenderer = null;
            hpText = null;
            ClearSnapshots();
        }

        private void OnDestroy()
        {
            if (healthBarRoot != null) Destroy(healthBarRoot);
        }

        /// <summary>
        /// 收到服务端权威位置快照时调用；仅缓存，不立即修改 transform。
        /// </summary>
        public void PushSnapshot(Vector3 worldPosition, float facing)
        {
            if (!initialized) return;

            // 缓冲满时丢弃最旧的一份，保持内存有界
            if (snapshots.Count >= maxSnapshots)
            {
                snapshots.RemoveAt(0);
            }

            snapshots.Add(new Snapshot
            {
                Position = worldPosition,
                Facing = facing,
                ArriveTime = Time.realtimeSinceStartup
            });
        }

        /// <summary>
        /// 每帧调用：按渲染时刻在快照之间插值，更新实体表现。
        /// </summary>
        public void Tick()
        {
            if (!initialized || snapshots.Count == 0) return;

            // 渲染时刻固定落后最新快照一段延迟，容忍网络到达抖动
            float renderTime = Time.realtimeSinceStartup - interpolationDelay;
            Vector3 targetPos;
            float targetFacing;

            if (renderTime <= snapshots[0].ArriveTime)
            {
                // 渲染时刻早于最早快照（刚创建/网络卡顿）：取最早快照
                targetPos = snapshots[0].Position;
                targetFacing = snapshots[0].Facing;
            }
            else if (renderTime >= snapshots[snapshots.Count - 1].ArriveTime)
            {
                // 渲染时刻晚于最新快照（延迟为 0 或短暂没收到新包）：取最新快照
                Snapshot latest = snapshots[snapshots.Count - 1];
                targetPos = latest.Position;
                targetFacing = latest.Facing;
            }
            else
            {
                // 找到夹住 renderTime 的前后两份快照并线性插值
                int i = 0;
                while (i < snapshots.Count - 1 && snapshots[i + 1].ArriveTime < renderTime)
                {
                    i++;
                }
                Snapshot a = snapshots[i];
                Snapshot b = snapshots[i + 1];
                float span = b.ArriveTime - a.ArriveTime;
                float t = span > 0f ? Mathf.Clamp01((renderTime - a.ArriveTime) / span) : 1f;

                targetPos = Vector3.Lerp(a.Position, b.Position, t);
                targetFacing = Mathf.Lerp(a.Facing, b.Facing, t);

                // 已消费的旧快照可以释放，保留 a 供下帧继续插值
                if (i > 1)
                {
                    snapshots.RemoveRange(0, i - 1);
                }
            }

            // 插值始终在「不含浮动的基准位置」上进行，最终再叠加 bobOffset 到 transform.position，
            // 这样行走浮动只影响显示，绝不会覆盖服务端权威 Y（本 bug 的根因就是直接写 root.transform.y）。
            Vector3 basePos = transform.position - new Vector3(0f, bobOffset, 0f);

            // 距离过大视为传送/重连，直接吸附，避免长距离插值“飞行”
            if ((targetPos - basePos).sqrMagnitude > teleportThreshold * teleportThreshold)
            {
                basePos = targetPos;
                hasLastRenderPos = false; // 传送后不产生位移，当作静止
            }
            else
            {
                // 指数平滑作为二次滤波：与帧率无关，进一步消除 tick 边界的细微台阶
                float alpha = 1f - Mathf.Exp(-20f * Time.deltaTime);
                basePos = Vector3.Lerp(basePos, targetPos, alpha);
            }

            // 判断是否在移动：用基准位置的实际位移速度，避免浮动/网络抖动误触发残影
            float dt = Mathf.Max(Time.deltaTime, 0.0001f);
            Vector2 frameDelta = new Vector2(basePos.x - lastRenderPos.x, basePos.y - lastRenderPos.y);
            float speed = hasLastRenderPos ? frameDelta.magnitude / dt : 0f;
            isMoving = speed > MoveSpeedEpsilon;
            lastRenderPos = basePos;
            hasLastRenderPos = true;

            // 左右朝向用 flipX 表示：按位置差（本地=自身输入、远端=广播位置）判断，
            // 位置差太小时再用广播 facing 的水平分量兜底，保证移动时朝向正确
            float moveDx = hasLastTickX ? targetPos.x - lastTickX : 0f;
            if (Mathf.Abs(moveDx) > 0.001f)
            {
                if (spriteRenderer != null) spriteRenderer.flipX = moveDx < 0f;
            }
            else
            {
                float cosFacing = Mathf.Cos(targetFacing);
                if (spriteRenderer != null && Mathf.Abs(cosFacing) > 0.1f)
                {
                    spriteRenderer.flipX = cosFacing < 0f;
                }
            }
            lastTickX = targetPos.x;
            hasLastTickX = true;

            // 朝向定义：本地玩家由 ClientLocalFacing 驱动（见 BattleCombatController.Update）；
            // 远端 / 训练机由连续两帧广播位置差推算，静止时保持上次朝向（A4）。
            if (!IsLocal)
            {
                if (hasLastRenderPos && frameDelta.sqrMagnitude > 0.0004f)
                {
                    remoteFacing = Mathf.Atan2(frameDelta.y, frameDelta.x);
                    hasRemoteFacing = true;
                }
                currentFacing = hasRemoteFacing ? remoteFacing : targetFacing;
            }
            else
            {
                currentFacing = targetFacing; // 本地箭头/辉光用广播朝向兜底，扇形指示器用 ClientLocalFacing
            }

            if (arrowRenderer != null)
            {
                arrowRenderer.transform.localRotation = Quaternion.Euler(0f, 0f, currentFacing * Mathf.Rad2Deg);
            }
            if (indicator != null && !IsLocal)
            {
                indicator.SetFacing(currentFacing);
            }
            if (glowRenderer != null && spriteRenderer != null)
            {
                glowRenderer.flipX = spriteRenderer.flipX;
            }

            // 受击闪白 0.08 秒：从白色 tween 回原色，结束时恢复阵营/死亡 alpha
            if (hitFlashTimer > 0f && spriteRenderer != null)
            {
                hitFlashTimer -= Time.deltaTime;
                float k = Mathf.Clamp01(hitFlashTimer / 0.08f); // 1=纯白 -> 0=原色
                Color c = Color.Lerp(hitFlashBaseColor, Color.white, k);
                c.a = Alive ? 1f : 0.35f;
                spriteRenderer.color = c;
            }

            ApplyMovementFeel();
            // 最终只把浮动叠加到基准位置上，完整保留服务端 X/Y
            transform.position = basePos + new Vector3(0f, bobOffset, 0f);
            SyncHealthBarPosition(); // 世界空间血条跟随角色

            // 占领成功闪光倒计时（仅表现）
            if (claimFlashTimer > 0f) claimFlashTimer -= Time.deltaTime;
        }

        /// <summary>行走手感：角色轻微上下浮动 + 脚下定时生成渐隐残影（仅移动时）</summary>
        private void ApplyMovementFeel()
        {
            if (spriteRenderer == null) return;

            if (isMoving)
            {
                bobTime += Time.deltaTime;
                bobOffset = Mathf.Sin(bobTime * BobFrequency) * BobAmplitude;

                afterimageTimer += Time.deltaTime;
                if (afterimageTimer >= AfterimageInterval)
                {
                    afterimageTimer -= AfterimageInterval;
                    SpawnAfterimage();
                }
            }
            else
            {
                bobOffset = 0f; // 停下回到原位，不影响服务端 Y
                afterimageTimer = AfterimageInterval; // 停下后重置，下次移动立即出第一个残影
            }
        }

        /// <summary>在角色脚下生成一个渐隐残影：同时最多 6 个、0.35 秒必销毁、静止不生成</summary>
        private void SpawnAfterimage()
        {
            if (spriteRenderer.sprite == null) return;

            // 超出上限时销毁最旧的残影，防止 Hierarchy 堆积
            while (liveAfterimages.Count >= MaxAfterimages)
            {
                AfterimageEffect oldest = liveAfterimages[0];
                liveAfterimages.RemoveAt(0);
                if (oldest != null) Destroy(oldest.gameObject);
            }

            GameObject ghost = new GameObject("Afterimage");
            ghost.transform.position = transform.position;
            ghost.AddComponent<SpriteRenderer>();
            var effect = ghost.AddComponent<AfterimageEffect>();
            effect.Init(spriteRenderer.sprite, spriteRenderer.flipX, transform.localScale,
                        AfterimageDuration, AfterimageAlpha, ArenaSortingOrder.Afterimage);
            liveAfterimages.Add(effect);
        }

        private void OnEnable()
        {
            RoomManager.OnPlayerNamesUpdated += RefreshName;
        }

        private void OnDisable()
        {
            RoomManager.OnPlayerNamesUpdated -= RefreshName;
        }

        /// <summary>昵称映射更新时刷新头顶文字，兼容「位置广播早于玩家列表广播」的到达顺序</summary>
        private void RefreshName()
        {
            if (!initialized || nameText == null) return;
            string name = IsBotId(PlayerId)
                ? "训练机"
                : FindRoomManager()?.GetPlayerName(PlayerId);
            if (string.IsNullOrEmpty(name)) name = $"玩家{PlayerId}";
            string shown = IsLocal ? name + "（我）" : name;
            // 昵称超过 12 个字符则截断加省略号，避免横向铺太宽挡住画面
            if (shown.Length > 12) shown = shown.Substring(0, 12) + "…";
            WorldLabel.SetText(nameText, shown);
        }

        private void ClearSnapshots()
        {
            snapshots.Clear();
        }
    }
}
