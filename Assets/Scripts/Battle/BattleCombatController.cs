// ============================================================================
// BattleCombatController.cs —— 客户端战斗输入与裁决反馈（服务端权威）
//
// 键位（J/K 相邻，不用 Q）：
//   * J 轻击（attack_type=1）       ：25 伤 / 0.4s（攻速 0.3s）
//   * 按住 J 超过 0.18s 松开 = 重击（attack_type=2）：45 伤 / 1.2s / 前摇 0.25s
//   * Space 突进（attack_type=3）   ：15 伤 / 位移 3m / 2.5s
//   * K 技能「裂地斩」（skill_id=1）：半径 2.6m AOE 40 伤 / 6.0s
//
// 沿用第10轮「本地冷却与特效一一对应」：冷却未到只飘灰字「冷却中 Xs」，
// 绝不播特效、不发请求；收到 CooldownEvent 用服务端 remain_ms 校正本地冷却。
// ============================================================================

using System;
using System.Collections;
using System.Collections.Generic;
using Game.Audio;
using Game.Net;
using Game.Protocol;
using Game.Room;
using UnityEngine;
using UnityEngine.EventSystems; // 第 20 轮：判断鼠标是否落在 UI 上，避免点 HUD 按钮漏成攻击

namespace Game.Battle
{
    /// <summary>战斗输入与表现控制器：与 NetClient / EntityManager 同物体挂载</summary>
    public class BattleCombatController : MonoBehaviour
    {
        #region Inspector 引用

        [Header("依赖（留空自动查找同物体组件）")]
        [SerializeField] private NetClient netClient;
        [SerializeField] private PlayerEntityManager entityManager;
        [SerializeField] private PlayerInput playerInput;

        #endregion

        #region 攻击与技能常量（与服务端一致）

        public const int ATK_LIGHT = 1;
        public const int ATK_HEAVY = 2;
        public const int ATK_DASH = 3;
        public const int SKILL_RIFT = 1;
        public const float HeavyHoldThreshold = 0.18f; // 按住 J 超过此时间松开判为重击
        public const float HeavyWindup = 0.25f;        // 重击前摇

        // 冷却由当前职业配置表决定（见 ClassConfigView）

        #endregion

        #region 对外只读状态（唯一真相：20Hz PlayerState 广播）

        public int LocalHp { get; private set; } = 100;
        public int LocalMaxHp { get; private set; } = 100;
        public int LocalScore { get; private set; } = 0;
        public int LocalKills => LocalScore;
        public bool LocalAlive { get; private set; } = true;
        public int LocalBuffFlags { get; private set; } = 0;
        public int ClassId { get; private set; } = 1;

        // HUD 技能栏冷却查询（1 位小数显示）
        public float LightCooldown => CooldownRemaining(ATK_LIGHT);
        public float HeavyCooldown => CooldownRemaining(ATK_HEAVY);
        public float DashCooldown => CooldownRemaining(ATK_DASH);
        public float SkillCooldownRemain => Mathf.Max(0f, skillReadyAt - Time.realtimeSinceStartup);
        public float CooldownOf(int slot) => slot == 4 ? SkillCooldownRemain : CooldownRemaining(slot);
        public float DurationOf(int slot) => slot == 4 ? ClassConfigView.Of(ClassId).SkillCd
                                                      : (ClassConfigView.Of(ClassId).CdOf(slot) * (slot == 1 ? HasteMult : 1f));
        public string ClassName => ClassConfigView.NameOf(ClassId);
        public string SkillName => ClassConfigView.SkillNameOf(ClassId);
        public bool ShieldActive { get; private set; }

        // 中央提示 / 反馈
        public bool LocalDead => !LocalAlive;
        public string CenterBanner { get; private set; }
        public int StandingZoneId { get; private set; } = -1;
        public float StandingSeconds { get; private set; }
        public const float CaptureSeconds = 2.0f;
        public string FeedbackText { get; private set; }
        public Color FeedbackColor { get; private set; } = Color.gray;
        public float FeedbackTimer { get; private set; }
        public float HitFlashRemaining => hitFlashRemaining;
        public int PingMs { get; private set; }
        public float Fps { get; private set; } = 60f;
        public bool InBattle { get; private set; }

        // ---- 结算统计（均由服务端广播事件累加，不改动任何战斗数值与判定） ----
        public int TotalDamageDealt { get; private set; }
        public int TotalDamageTaken { get; private set; }
        public int LocalDeaths { get; private set; }
        public float SurviveSeconds { get; private set; }
        public bool ResultShown { get; private set; }
        // 第 22 轮：暴露我方 playerId 与 20Hz PlayerState 里的计分数据，供 HUD 与 CoinField 展示
        public long LocalPlayerId => localPlayerId;
        public int LocalTotalScore { get; private set; }
        public int LocalCoinScore { get; private set; }
        public int LocalKillScore { get; private set; }
        public int LocalStreak { get; private set; }
        /// <summary>战场表现层是否被冻结（结算卡片展示期间为 true）</summary>
        public bool Frozen => BattleFreeze.Frozen;

        /// <summary>结算数据结构</summary>
        public struct BattleResult
        {
            public bool Victory;
            public int Kills;
            public int Deaths;
            public int DamageDealt;
            public int DamageTaken;
            public float SurviveSeconds;
            public bool Manual; // 第 19 轮：true=手动点「结算」触发，标题显示「本局结束」不显示胜负
        }

        /// <summary>击杀播报事件：(播报文案, 是否连杀, 连杀倍数 0/2/3/4)</summary>
        public event Action<string, bool, int> OnKillAnnounce;
        /// <summary>战斗结算事件（触发结算卡片展示）</summary>
        public event Action<BattleResult> OnBattleResult;
        /// <summary>新一局重置事件（房间号变化：隐藏结算卡片、恢复输入）</summary>
        public event Action OnRoundReset;

        private float HasteMult => (LocalBuffFlags & 2) != 0 ? 0.75f : 1f;

        #endregion

        #region 私有字段

        private const float HitFlashDuration = 0.15f;
        private const float HitWindow = 0.3f;
        private long localPlayerId;
        private readonly float[] readyAt = new float[4]; // 1/2/3 攻击就绪时刻
        private float skillReadyAt = -10f;
        private float hitFlashRemaining;
        private float centerBannerTimer;
        private float hitWindowRemaining;
        private bool hitWindowConfirmed;
        private float lastBroadcastArrive = -1f;
        private float smoothedPing = 50f;

        // J 蓄力检测
        private bool jHeld;
        private float jPressTime;
        private int lastSentAttackType = ATK_LIGHT; // 仅用于命中音效分型，不参与任何判定或冷却

        // 击杀播报 / 连杀 / 结算统计
        private readonly List<float> localKillTimes = new List<float>(); // 本地玩家 8 秒内的击杀时刻
        private int localKillCount; // 从 KillEvent 累加的权威击杀数，用于结算快照（不依赖 20Hz 广播到达顺序）
        private int suppressMouseAttackFrame = -1; // 第 19 轮：解冻当帧吞掉「再来一局」的鼠标左键，避免误发攻击
        private const float KillStreakWindow = 8f;
        private const int LoseDeathThreshold = 3; // 累计死亡 3 次判失败
        private float battleEnterTime = -1f;
        private string lastStatRoomId;          // 统计按房间号变化清零，不因复活导致的 InBattle 抖动清零
        private BattleResult pendingResult;     // 判胜负那一刻抓取的统计快照
        private bool hasSnapshot;               // pendingResult 是否为有效快照
        private bool resultPending;
        private Coroutine resultCoroutine;

        #endregion

        #region 生命周期

        private void Awake()
        {
            if (netClient == null) netClient = GetComponent<NetClient>();
            if (entityManager == null) entityManager = GetComponent<PlayerEntityManager>();
            if (playerInput == null) playerInput = GetComponent<PlayerInput>();
        }

        private void Start()
        {
            if (netClient == null)
            {
                Debug.LogError("[BattleCombatController] 未找到 NetClient，战斗不可用");
                enabled = false;
                return;
            }
            netClient.OnPacket += HandlePacket;
            netClient.OnLoginRsp += HandleLoginRsp;
        }

        private void OnDestroy()
        {
            if (netClient != null)
            {
                netClient.OnPacket -= HandlePacket;
                netClient.OnLoginRsp -= HandleLoginRsp;
            }
        }

        private void Update()
        {
            if (hitFlashRemaining > 0f) hitFlashRemaining -= Time.deltaTime;
            if (centerBannerTimer > 0f) centerBannerTimer -= Time.deltaTime;
            if (FeedbackTimer > 0f) FeedbackTimer -= Time.deltaTime;
            if (Time.deltaTime > 0.0001f) Fps = Mathf.Lerp(Fps, 1f / Time.deltaTime, 0.1f);

            if (hitWindowRemaining > 0f)
            {
                hitWindowRemaining -= Time.deltaTime;
                if (hitWindowRemaining <= 0f && !hitWindowConfirmed)
                {
                    ShowFeedback("未命中", new Color(0.75f, 0.78f, 0.82f, 1f), 0.4f);
                    var missSelf = entityManager != null ? entityManager.LocalEntity : null;
                    if (missSelf != null) missSelf.ShowMissText();
                }
            }

            // 统计清零只按房间号变化触发：复活瞬间实体短暂消失导致 InBattle 抖动，不清零统计
            string roomId = RoomManagerRef()?.CurrentRoomId;
            if (roomId != lastStatRoomId)
            {
                lastStatRoomId = roomId;
                battleEnterTime = Time.realtimeSinceStartup;
                TotalDamageDealt = 0;
                TotalDamageTaken = 0;
                LocalDeaths = 0;
                localKillCount = 0;
                SurviveSeconds = 0f;
                ResultShown = false;
                BattleFreeze.Set(false); // 新一局：解冻战场表现层
                SuppressMouseAttackOneFrame(); // 第 19 轮：房间切换解冻当帧同样吞掉鼠标左键
                if (resultCoroutine != null) { StopCoroutine(resultCoroutine); resultCoroutine = null; }
                resultPending = false;
                hasSnapshot = false;
                localKillTimes.Clear();
                OnRoundReset?.Invoke();
            }

            var local = entityManager != null ? entityManager.LocalEntity : null;
            InBattle = !string.IsNullOrEmpty(roomId) && local != null;
            // 冻结期间存活计时不再累加（结算卡片展示的是判胜负那一刻的快照）
            if (!BattleFreeze.Frozen && InBattle && LocalAlive) SurviveSeconds += Time.deltaTime;
            if (local != null && playerInput != null)
                local.SetLocalIndicatorFacing(playerInput.ClientLocalFacing);

            // 站圈进度
            int zone = -1;
            if (local != null && LocalAlive)
                zone = ArenaCaptureZones.ZoneAt(new Vector2(local.transform.position.x, local.transform.position.y));
            if (zone != StandingZoneId) { StandingZoneId = zone; StandingSeconds = 0f; }
            if (StandingZoneId >= 0) StandingSeconds += Time.deltaTime;
            if (centerBannerTimer <= 0f) CenterBanner = null;

            HandleInput(local);
        }

        private RoomManager RoomManagerRef() => GetComponent<RoomManager>() ?? FindObjectOfType<RoomManager>();

        private float CooldownRemaining(int type)
        {
            return Mathf.Max(0f, readyAt[type] - Time.realtimeSinceStartup);
        }

        /// <summary>选择职业：立刻发送 ClassSelectReq（服务端权威确认后广播 ClassSelectEvent）</summary>
        public void SelectClass(int classId)
        {
            if (netClient == null || !netClient.IsConnected || localPlayerId <= 0) return;
            netClient.Send(new Packet
            {
                ClassSelectReq = new ClassSelectReq { PlayerId = (int)localPlayerId, ClassId = classId }
            });
            Debug.Log($"[职业] 请求切换职业 classId={classId}");
        }

        private void HandleInput(PlayerEntity local)
        {
            // 结算卡片显示期间屏蔽本地键盘/鼠标攻击输入（只在客户端屏蔽，不暂停服务端）
            if (ResultShown) return;
            if (netClient == null || !netClient.IsConnected || localPlayerId <= 0) return;
            bool canAct = local != null && local.Alive;

            // J 按住蓄力 -> 松开判轻击/重击
            if (Input.GetKeyDown(KeyCode.J))
            {
                jHeld = true;
                jPressTime = Time.realtimeSinceStartup;
            }
            if (jHeld)
            {
                bool charging = canAct && (Time.realtimeSinceStartup - jPressTime) >= HeavyHoldThreshold
                                && CooldownRemaining(ATK_HEAVY) <= 0f;
                if (local != null) local.SetCharging(charging);
            }
            if (Input.GetKeyUp(KeyCode.J) && jHeld)
            {
                jHeld = false;
                if (local != null) local.SetCharging(false);
                if (canAct)
                {
                    float held = Time.realtimeSinceStartup - jPressTime;
                    TryAttack(held >= HeavyHoldThreshold ? ATK_HEAVY : ATK_LIGHT);
                }
            }
            // 鼠标左键始终轻击；第 19 轮：解冻当帧吞掉点击「再来一局」的那次鼠标左键（保留 SuppressMouseAttackOneFrame）；
            // 第 20 轮：从根上判断指针是否落在 UI 上，点任何 HUD 按钮都不会漏成攻击，键盘 J/K 不受影响
            bool mouseSuppressed = Time.frameCount <= suppressMouseAttackFrame;
            bool pointerOverUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            if (Input.GetMouseButtonDown(0) && canAct && !mouseSuppressed && !pointerOverUI)
                TryAttack(ATK_LIGHT);
            // Space 突进
            if (Input.GetKeyDown(KeyCode.Space) && canAct) TryAttack(ATK_DASH);
            // K 技能
            if (Input.GetKeyDown(KeyCode.K) && canAct) TrySkill(SKILL_RIFT);
        }

        /// <summary>发起一次攻击：本地冷却未到只飘灰字，不播特效不发请求</summary>
        public void TryAttack(int attackType)
        {
            if (ResultShown) return; // 结算卡片显示期间屏蔽攻击
            if (netClient == null || !netClient.IsConnected || localPlayerId <= 0) return;
            var local = entityManager != null ? entityManager.LocalEntity : null;
            if (local == null || !local.Alive) return;

            float cd = CooldownRemaining(attackType);
            if (cd > 0.01f)
            {
                ShowFeedback($"冷却中 {cd:F1}s", new Color(0.75f, 0.78f, 0.82f, 1f), 0.35f);
                return;
            }
            float total = ClassConfigView.Of(ClassId).CdOf(attackType) * (attackType == ATK_LIGHT ? HasteMult : 1f);
            readyAt[attackType] = Time.realtimeSinceStartup + total;
            lastSentAttackType = attackType;

            // 音效：轻击 hit_light / 重击 hit_heavy / 突进 skill
            AudioManager.Play(attackType == ATK_HEAVY ? "hit_heavy"
                : attackType == ATK_DASH ? "skill" : "hit_light");

            float facing = playerInput != null ? playerInput.ClientLocalFacing : local.Facing;
            netClient.Send(new Packet
            {
                AttackReq = new AttackReq { PlayerId = (int)localPlayerId, Facing = facing, AttackType = attackType }
            });
            Debug.Log($"[战斗] 发送攻击 type={attackType} facing={facing:F3}");

            local.SetLocalIndicatorFacing(facing);
            if (attackType == ATK_LIGHT)
            {
                local.PulseAttackIndicator();
                FxPlayer.PlaySlash(local.transform.position, facing);
            }
            else if (attackType == ATK_HEAVY)
            {
                local.StartHeavyWindup(HeavyWindup); // 0.25 秒前摇倒计时弧
            }
            else if (attackType == ATK_DASH)
            {
                FxPlayer.PlayDashTrail(local.transform.position, facing);
            }
            hitWindowRemaining = HitWindow;
            hitWindowConfirmed = false;
        }

        /// <summary>发起一次技能（K 裂地斩）</summary>
        public void TrySkill(int skillId)
        {
            if (ResultShown) return; // 结算卡片显示期间屏蔽技能
            if (netClient == null || !netClient.IsConnected || localPlayerId <= 0) return;
            var local = entityManager != null ? entityManager.LocalEntity : null;
            if (local == null || !local.Alive) return;

            float cd = SkillCooldownRemain;
            if (cd > 0.01f)
            {
                ShowFeedback($"冷却中 {cd:F1}s", new Color(0.75f, 0.78f, 0.82f, 1f), 0.35f);
                return;
            }
            skillReadyAt = Time.realtimeSinceStartup + ClassConfigView.Of(ClassId).SkillCd;
            AudioManager.Play("skill");
            float facing = playerInput != null ? playerInput.ClientLocalFacing : local.Facing;
            netClient.Send(new Packet
            {
                SkillReq = new SkillReq { PlayerId = (int)localPlayerId, SkillId = skillId, Facing = facing }
            });
            Debug.Log($"[战斗] 发送技能 skill={skillId}");
        }

        private void ShowFeedback(string text, Color color, float duration)
        {
            FeedbackText = text;
            FeedbackColor = color;
            FeedbackTimer = duration;
        }

        #endregion

        #region 网络回调

        private void HandleLoginRsp(LoginRsp rsp)
        {
            if (rsp != null && rsp.Code == 0) localPlayerId = rsp.PlayerId;
        }

        private void SyncFromBroadcast(PlayerPositionBroadcast broadcast)
        {
            if (broadcast == null) return;
            float now = Time.realtimeSinceStartup;
            if (lastBroadcastArrive > 0f)
            {
                smoothedPing = Mathf.Lerp(smoothedPing, (now - lastBroadcastArrive) * 1000f, 0.15f);
                PingMs = Mathf.RoundToInt(smoothedPing);
            }
            lastBroadcastArrive = now;
            if (localPlayerId <= 0) return;
            var states = broadcast.States;
            for (int i = 0; i < states.Count; i++)
            {
                PlayerState st = states[i];
                if (st.PlayerId != localPlayerId) continue;
                LocalHp = st.Hp;
                LocalMaxHp = st.MaxHp > 0 ? st.MaxHp : 100;
                LocalAlive = st.Alive;
                LocalScore = st.Score;
                LocalBuffFlags = st.BuffFlags;
                // 第 22 轮：同步计分赛数据（总积分/金币分/击杀分/连杀）
                LocalTotalScore = st.TotalScore;
                LocalCoinScore = st.CoinScore;
                LocalKillScore = st.KillScore;
                LocalStreak = st.Streak;
                if (ClassId != st.ClassId)
                {
                    ClassId = st.ClassId;
                    var selfObj = entityManager != null ? entityManager.LocalEntity : null;
                    if (selfObj != null) selfObj.ApplyClass(ClassId);
                }
                return;
            }
        }

        private void HandleZoneClaim(ZoneClaimEvent ev)
        {
            Debug.Log($"[占点] player={ev.PlayerId} zone={ev.ZoneId} buff={ev.BuffType}");
            if (ev.PlayerId == localPlayerId && entityManager != null)
            {
                PlayerEntity self = entityManager.LocalEntity;
                if (self != null) self.FlashZoneClaim(ev.ZoneId, ev.BuffType);
            }
        }

        private void HandleClassSelect(ClassSelectEvent ev)
        {
            if (entityManager != null && entityManager.TryGetEntity(ev.PlayerId, out PlayerEntity ent))
            {
                ent.ApplyClass(ev.ClassId);
            }
            if (ev.PlayerId == localPlayerId)
            {
                ClassId = ev.ClassId;
                LocalMaxHp = ev.MaxHp;
                LocalHp = ev.MaxHp;
                // 切换职业后清空冷却，避免沿用上一个职业的冷却
                for (int i = 1; i <= 3; i++) readyAt[i] = -10f;
                skillReadyAt = -10f;
                Debug.Log($"[职业] 确认职业={ClassName} maxHp={ev.MaxHp}");
            }
        }

        private void HandleCooldown(CooldownEvent ev)
        {
            if (ev.PlayerId != localPlayerId) return;
            // 用服务端 remain_ms 校正本地冷却；attack_type >= 100 表示技能
            float remain = ev.RemainMs / 1000f;
            if (ev.AttackType >= 100) skillReadyAt = Time.realtimeSinceStartup + remain;
            else if (ev.AttackType >= 1 && ev.AttackType <= 3)
                readyAt[ev.AttackType] = Time.realtimeSinceStartup + remain;
            ShowFeedback($"冷却中 {remain:F1}s", new Color(0.75f, 0.78f, 0.82f, 1f), 0.35f);
        }

        private void HandleSkillEvent(SkillEvent ev)
        {
            // hit_count 负数表示特殊表现：
            //  -2 法师轻击光线、-3 法师冰锥轨迹、-1 坦克护盾开启、-4 训练机挥砍前摇；>=0 为职业 K 技能冲击波
            if (ev.HitCount == -4)
            {
                Vector3 botPos = new Vector3(ev.X, ev.Y, 0f);
                float facing = ev.Damage / 100f; // 借 damage 字段传朝向
                FxPlayer.PlayBotWindup(botPos, facing, ev.Radius > 0 ? ev.Radius : 0.35f);
                return;
            }
            if (ev.HitCount == -2 || ev.HitCount == -3)
            {
                Vector3 from = new Vector3(ev.Radius, ev.Damage / 100f, 0f); // 借字段传起点
                Vector3 to = new Vector3(ev.X, ev.Y, 0f);
                if (ev.HitCount == -2) FxPlayer.PlayMageBeam(from, to);
                else FxPlayer.PlayIceShard(from, to);
                return;
            }
            if (ev.HitCount == -1)
            {
                // 坦克护盾：开启 2 秒金色球壳
                if (ev.CasterId == localPlayerId && entityManager != null)
                {
                    var selfObj = entityManager.LocalEntity;
                    if (selfObj != null) selfObj.SetShield(true);
                    ShieldActive = true;
                    StartCoroutine(EndShieldAfter(ev.Radius));
                }
                Debug.Log($"[技能] 护盾 caster={ev.CasterId} 持续={ev.Radius}s");
                return;
            }
            // 职业 K 技能冲击波：半径取服务端广播值，与判定一致
            FxPlayer.PlaySkillRift(new Vector3(ev.X, ev.Y, 0f), ev.Radius > 0 ? ev.Radius : FxPlayer.SkillRiftRadius);
            Debug.Log($"[技能] {SkillName} caster={ev.CasterId} hit={ev.HitCount} radius={ev.Radius}");
        }

        private IEnumerator EndShieldAfter(float seconds)
        {
            yield return new WaitForSeconds(seconds);
            ShieldActive = false;
            if (entityManager != null && entityManager.LocalEntity != null)
                entityManager.LocalEntity.SetShield(false);
        }

        private void HandlePacket(Packet packet)
        {
            if (packet == null) return;
            // 第 18 轮：冻结期间丢弃全部战斗包（伤害/击杀/技能/广播/占点），
            // 从源头掐断飘字、受击闪白、特效与音效，避免"结算了但还在打"。
            if (BattleFreeze.Frozen) return;
            switch (packet.BodyCase)
            {
                case Packet.BodyOneofCase.PlayerPositionBroadcast:
                    SyncFromBroadcast(packet.PlayerPositionBroadcast);
                    break;
                case Packet.BodyOneofCase.ZoneClaimEvent:
                    HandleZoneClaim(packet.ZoneClaimEvent);
                    break;
                case Packet.BodyOneofCase.ClassSelectEvent:
                    HandleClassSelect(packet.ClassSelectEvent);
                    break;
                case Packet.BodyOneofCase.CooldownEvent:
                    HandleCooldown(packet.CooldownEvent);
                    break;
                case Packet.BodyOneofCase.SkillEvent:
                    HandleSkillEvent(packet.SkillEvent);
                    break;
                case Packet.BodyOneofCase.DamageEvent:
                    HandleDamage(packet.DamageEvent);
                    break;
                case Packet.BodyOneofCase.KillEvent:
                    HandleKill(packet.KillEvent);
                    break;
                default:
                    break;
            }
        }

        private void HandleDamage(DamageEvent ev)
        {
            PlayerEntity target = null;
            if (entityManager != null) entityManager.TryGetEntity(ev.TargetId, out target);
            PlayerEntity attacker = null;
            if (entityManager != null) entityManager.TryGetEntity(ev.AttackerId, out attacker);

            // 统计总伤害（客户端累加，不改动服务端数值）
            if (ev.AttackerId == localPlayerId) TotalDamageDealt += ev.Damage;
            if (ev.TargetId == localPlayerId) TotalDamageTaken += ev.Damage;

            bool crit = ev.Damage == 35 && attacker != null && attacker.ClassId == 2; // 刺客背后暴击
            bool heavy = ev.Damage == 45; // 重击
            if (target != null)
            {
                FxPlayer.PlayHit(target.transform.position);
                // 飘字规范：自己受击红色 "-{伤害}"；重击/暴击橙黄 "暴击 -{伤害}"；普通命中白色
                if (ev.TargetId == localPlayerId) target.ShowSelfHurtText(ev.Damage);
                else target.ShowDamageText(ev.Damage, crit || heavy);
                target.FlashWhite();
            }
            else FxPlayer.PlayHit(Vector3.zero);

            // 命中窗口：重击/突进结算也在窗口内，因此这里放宽到 attacker=自己且窗口内
            if (ev.AttackerId == localPlayerId)
            {
                // 命中音效：按最近一次攻击类型播 hit_heavy / hit_light
                AudioManager.Play(lastSentAttackType == ATK_HEAVY ? "hit_heavy" : "hit_light");
                // 重击前摇 0.25s 结算瞬间：播更强的红色挥砍（伤害 45 唯一对应重击）
                if (ev.Damage == 45)
                {
                    var self = entityManager != null ? entityManager.LocalEntity : null;
                    if (self != null)
                        FxPlayer.PlayHeavySlash(self.transform.position, playerInput != null ? playerInput.ClientLocalFacing : self.Facing);
                }
                if (hitWindowRemaining > 0f && !hitWindowConfirmed)
                {
                    hitWindowConfirmed = true;
                    hitWindowRemaining = 0f;
                    ShowFeedback("命中", new Color(0.4f, 1f, 1f, 1f), 0.4f);
                }
            }
            if (ev.TargetId == localPlayerId)
            {
                hitFlashRemaining = HitFlashDuration;
                AudioManager.Play(ev.RemainHp <= 0 ? "death" : "hurt");
            }
            Debug.Log($"[战斗] 受击 target={ev.TargetId} attacker={ev.AttackerId} damage={ev.Damage} remainHp={ev.RemainHp}");
        }

        private string DisplayName(long id)
        {
            if (id >= 90000) return "训练机";
            RoomManager rm = RoomManagerRef();
            string n = rm != null ? rm.GetPlayerName(id) : null;
            if (string.IsNullOrEmpty(n)) n = id == localPlayerId ? "我" : $"玩家{id}";
            return n;
        }

        private void HandleKill(KillEvent ev)
        {
            Debug.Log($"[战斗] 击杀 killer={ev.KillerId} victim={ev.VictimId}");

            // 击杀播报："{击杀者} 击杀 {被击杀者}"，连杀 2/3/4 额外显示 双杀/三杀/四杀
            string announce = $"{DisplayName(ev.KillerId)} 击杀 {DisplayName(ev.VictimId)}";
            int streak = 0;
            if (ev.KillerId == localPlayerId)
            {
                AudioManager.Play("kill");
                CenterBanner = ev.VictimId >= 90000 ? "击杀 训练机" : "击杀 玩家";
                centerBannerTimer = 1.0f;

                float now = Time.realtimeSinceStartup;
                localKillTimes.RemoveAll(t => now - t > KillStreakWindow);
                localKillTimes.Add(now);
                localKillCount++;
                streak = localKillTimes.Count;
                OnKillAnnounce?.Invoke(announce, streak >= 2, Mathf.Min(4, streak));
            }
            else
            {
                OnKillAnnounce?.Invoke(announce, false, 0);
            }

            if (ev.VictimId == localPlayerId)
            {
                LocalDeaths++;
                // 死亡不弹结算，正常复活；仅累计死亡达到 3 次判失败弹结算
                if (LocalDeaths >= LoseDeathThreshold)
                {
                    ScheduleResult(false);
                }
                else
                {
                    CenterBanner = "复活中…";
                    centerBannerTimer = 1.2f;
                }
            }
            else if (ev.KillerId == localPlayerId && ev.VictimId >= 90000)
            {
                // 击杀训练机判胜利，先播击杀播报，1.6 秒后弹结算
                ScheduleResult(true);
            }
        }

        /// <summary>
        /// 判胜负的这一刻立刻抓取统计快照存入 pendingResult，
        /// 结算卡片只展示快照，不再读取 1.6 秒后可能已被清零/变化的实时统计。
        /// </summary>
        private void ScheduleResult(bool victory)
        {
            if (ResultShown || resultPending) return;
            resultPending = true;
            hasSnapshot = true;
            pendingResult = new BattleResult
            {
                Manual = false, // 第 19 轮：判胜负触发（死满3次/击杀训练机），保留「失败/胜利」
                Victory = victory,
                Kills = localKillCount,
                Deaths = LocalDeaths,
                DamageDealt = TotalDamageDealt,
                DamageTaken = TotalDamageTaken,
                SurviveSeconds = SurviveSeconds
            };
            if (resultCoroutine != null) StopCoroutine(resultCoroutine);
            resultCoroutine = StartCoroutine(DelayedResult());
        }

        private IEnumerator DelayedResult()
        {
            yield return new WaitForSeconds(1.6f);
            resultPending = false;
            resultCoroutine = null;
            TriggerResult();
        }

        /// <summary>展示结算快照；手动触发时现抓当前统计作为快照</summary>
        public void TriggerResult()
        {
            if (ResultShown) return;
            resultPending = false;
            if (resultCoroutine != null) { StopCoroutine(resultCoroutine); resultCoroutine = null; }
            ResultShown = true;
            BattleFreeze.Set(true); // 第 18 轮：结算弹出即冻结战场表现层（位置/特效/音效/飘字全停）
            if (playerInput != null) playerInput.SetPaused(true); // 屏蔽移动输入
            if (!hasSnapshot)
            {
                // 手动点「结算」且无判胜负快照时，现抓一份实时统计
                // 第 19 轮：标记 Manual=true，标题显示「本局结束」而非「失败/胜利」
                pendingResult = new BattleResult
                {
                    Manual = true,
                    Victory = localKillCount > LocalDeaths,
                    Kills = localKillCount,
                    Deaths = LocalDeaths,
                    DamageDealt = TotalDamageDealt,
                    DamageTaken = TotalDamageTaken,
                    SurviveSeconds = SurviveSeconds
                };
            }
            hasSnapshot = false;
            OnBattleResult?.Invoke(pendingResult);
        }

        /// <summary>
        /// 第 19 轮：解冻当帧吞掉一次鼠标左键攻击（记录当前帧号，HandleInput 同帧忽略鼠标攻击）。
        /// 供「再来一局」点击解冻时调用，键盘 J/K 不受影响。
        /// </summary>
        public void SuppressMouseAttackOneFrame()
        {
            suppressMouseAttackFrame = Time.frameCount;
        }

        /// <summary>再来一局：重置统计并恢复输入，继续当前战斗</summary>
        public void RestartRound()
        {
            ResultShown = false;
            BattleFreeze.Set(false); // 第 18 轮：解冻，恢复战场推进与表现
            SuppressMouseAttackOneFrame(); // 第 19 轮：解冻当帧吞掉点击「再来一局」的鼠标左键
            resultPending = false;
            hasSnapshot = false;
            if (resultCoroutine != null) { StopCoroutine(resultCoroutine); resultCoroutine = null; }
            if (playerInput != null) playerInput.SetPaused(false);
            TotalDamageDealt = 0;
            TotalDamageTaken = 0;
            LocalDeaths = 0;
            localKillCount = 0;
            SurviveSeconds = 0f;
            localKillTimes.Clear();
            battleEnterTime = Time.realtimeSinceStartup;
        }

        #endregion
    }
}
