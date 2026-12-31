// ============================================================================
// BattleHud.cs —— 战斗中常驻 HUD（UGUI + 内置 Arial，面板尺寸按 preferredWidth/Height 实测）
//
// 布局：
//   * 左上：260x22 血条 + 三行独立 Text（HP / 职业·击杀·分数 / Buff），均不裁切不重叠；
//   * 右上：房间号 / 在线人数 / 场上实体 / FPS·Ping 四条各自一行、右对齐、完整可见；
//   * 底部中央：4 格技能栏 J 轻击 / J长按 重击 / Space 突进 / K <职业技能名>；
//   * 屏幕中央：占领进度、击杀横幅、复活中；底部中央：冷却中/命中/未命中反馈；
//   * 受击时屏幕边缘红闪 0.15 秒。
//
// 仅战斗阶段（combat.InBattle）显示；主菜单阶段由 MainMenuUI 负责。
// ============================================================================

using Game.Audio;
using Game.Battle;
using Game.Net;
using Game.Room;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UIMgr
{
    /// <summary>常驻战斗 HUD：挂在 NetManager 上，自动查找同物体组件</summary>
    public class BattleHud : MonoBehaviour
    {
        private const int BodySize = 18;   // 正文字号
        private const int TitleSize = 22;  // 标题字号
        private const float Pad = 12f;     // 面板左右/上下内边距
        private const float LineGap = 4f;
        private const float LineScale = 1.4f;
        private const float LineH = BodySize * LineScale;

        [Header("依赖（留空自动查找）")]
        [SerializeField] private BattleCombatController combat;
        [SerializeField] private PlayerEntityManager entityManager;
        [SerializeField] private NetClient netClient;
        [SerializeField] private RoomManager roomManager;

        // buff 剩余秒数：客户端在 flags 变化时按 15 秒倒计时自己算
        private readonly float[] buffRemain = new float[4];
        private int lastBuffFlags;

        private RectTransform root;
        private RectTransform flashTop, flashBottom, flashLeft, flashRight;
        private RectTransform topLeftPanel, topRightPanel;
        private RectTransform hpFill;
        private Text hpText, classKillsText, buffText;
        // 第 22 轮：左上倒计时与积分行
        private Text matchStateText, matchScoreText;
        private int matchPhase, matchRemainMs, matchRoundIndex;
        private readonly Text[] rightLines = new Text[4];
        private readonly RectTransform[] slotBg = new RectTransform[4];
        private readonly RectTransform[] slotFill = new RectTransform[4];
        private readonly Text[] slotText = new Text[4];
        private Text centerText, feedbackText;

        // 任务 C：击杀播报 + 连杀
        private RectTransform killBannerRoot;
        private Text killAnnounceText, multiKillText;
        private float killAnnounceTimer;
        private const float KillAnnounceDuration = 1.5f;
        private const float KillFade = 0.25f;

        // 任务 D：结算卡片
        private GameObject resultRoot;
        private Text resultTitle, resultBody;

        // 任务 E：音量切换按钮
        private Button volumeBtn;
        private Text volumeBtnText;
        private const string VolumeMuteKey = "MiniArena_SoundMuted";
        private bool soundMuted;

        // 第 22 轮：动态挂载的金币表现组件
        private CoinField coinField;

        // 缓存上次的文本，仅在内容变化时重算面板宽度，避免每帧 ForceUpdateCanvases
        private string lastLeft2, lastLeft3;
        private readonly string[] lastRight = new string[4];

        private static readonly Color Primary = new Color(0.90f, 0.95f, 1f, 1f);
        private static readonly Color Cyan = new Color(0.45f, 1f, 1f, 1f);
        private static readonly Color Green = new Color(0.6f, 1f, 0.7f, 1f);
        private static readonly Color Mint = new Color(0.45f, 1f, 0.85f, 1f);

        private void Awake()
        {
            if (combat == null) combat = GetComponent<BattleCombatController>();
            if (entityManager == null) entityManager = GetComponent<PlayerEntityManager>();
            if (netClient == null) netClient = GetComponent<NetClient>();
            if (roomManager == null) roomManager = GetComponent<RoomManager>();
        }

        private void Start()
        {
            root = UGuiFactory.EnsureCanvas(gameObject, "BattleHudCanvas", 10);
            BuildUi();

            // 音量状态从 PlayerPrefs 恢复并同步到 AudioManager
            soundMuted = PlayerPrefs.GetInt(VolumeMuteKey, 0) == 1;
            AudioManager.Ensure().SetMute(soundMuted);
            UpdateVolumeBtn();

            if (combat != null)
            {
                combat.OnKillAnnounce += HandleKillAnnounce;
                combat.OnBattleResult += HandleBattleResult;
                combat.OnRoundReset += HandleRoundReset;
            }

            // 第 22 轮：动态挂载金币表现组件（不改场景 .unity），并订阅计分赛网络消息
            coinField = GetComponent<CoinField>();
            if (coinField == null) coinField = gameObject.AddComponent<CoinField>();
            coinField.Init(netClient);
            if (netClient != null) netClient.OnPacket += HandleMatchPacket;
        }

        private void OnDestroy()
        {
            if (combat != null)
            {
                combat.OnKillAnnounce -= HandleKillAnnounce;
                combat.OnBattleResult -= HandleBattleResult;
                combat.OnRoundReset -= HandleRoundReset;
            }
            if (netClient != null) netClient.OnPacket -= HandleMatchPacket;
        }

        /// <summary>第 22 轮：处理倒计时、连杀与结算排行榜消息</summary>
        private void HandleMatchPacket(Game.Protocol.Packet packet)
        {
            if (packet == null) return;
            switch (packet.BodyCase)
            {
                case Game.Protocol.Packet.BodyOneofCase.MatchStateEvent:
                    HandleMatchState(packet.MatchStateEvent);
                    break;
                case Game.Protocol.Packet.BodyOneofCase.StreakEvent:
                    HandleStreakEvent(packet.StreakEvent);
                    break;
                case Game.Protocol.Packet.BodyOneofCase.MatchResultEvent:
                    HandleMatchResult(packet.MatchResultEvent);
                    break;
                default:
                    break;
            }
        }

        private void HandleMatchState(Game.Protocol.MatchStateEvent ev)
        {
            if (ev == null) return;
            matchPhase = ev.Phase;
            matchRemainMs = ev.RemainMs;
            matchRoundIndex = ev.RoundIndex;
            // 收到 phase=1 的新一局：自动隐藏上一局排行榜面板
            if (ev.Phase == 1)
            {
                if (resultRoot != null) resultRoot.SetActive(false);
                // 第 25 轮：新一局必须解冻输入与战场表现，否则上一局结算冻结的输入会一直卡住（WASD 不动）
                if (combat != null) combat.RestartRound();
                else
                {
                    var pi0 = GetComponent<PlayerInput>();
                    if (pi0 != null) pi0.SetPaused(false);
                    BattleFreeze.Set(false);
                }
            }
        }

        private void HandleStreakEvent(Game.Protocol.StreakEvent ev)
        {
            if (ev == null || combat == null || ev.PlayerId != combat.LocalPlayerId) return;
            if (killAnnounceText == null || multiKillText == null) return;
            killAnnounceText.text = "连杀 ×" + ev.Multiplier;
            multiKillText.text = ev.Streak == 2 ? "双杀 ×2"
                : ev.Streak == 3 ? "三杀 ×4"
                : ev.Streak >= 4 ? "四杀 ×8" : string.Empty;
            multiKillText.fontSize = 44;
            killAnnounceTimer = KillAnnounceDuration;
            Debug.Log($"[连杀] streak={ev.Streak} mult={ev.Multiplier} bonus={ev.BonusScore}");
        }

        /// <summary>第 22 轮：显示 3 分钟计分赛排行榜（复用 resultRoot/resultTitle/resultBody）</summary>
        private void HandleMatchResult(Game.Protocol.MatchResultEvent ev)
        {
            if (ev == null || resultRoot == null) return;
            int count = ev.Entries.Count;
            Game.Protocol.ScoreEntry champion = null;
            for (int i = 0; i < count; i++)
            {
                if (ev.Entries[i].IsChampion || ev.Entries[i].PlayerId == ev.ChampionId)
                {
                    champion = ev.Entries[i];
                    break;
                }
            }
            string title = champion != null
                ? $"第 {ev.RoundIndex} 局结束 · 冠军：{champion.PlayerName}（{champion.TotalScore}）"
                : $"第 {ev.RoundIndex} 局结束";
            resultTitle.text = title;
            resultTitle.color = new Color(0.55f, 0.98f, 1f, 1f);
            resultTitle.fontSize = 24;

            var sb = new System.Text.StringBuilder();
            int rows = Mathf.Min(count, 8);
            for (int i = 0; i < rows; i++)
            {
                Game.Protocol.ScoreEntry e = ev.Entries[i];
                string name = e.IsBot ? e.PlayerName + "(AI)" : e.PlayerName;
                // 列宽对齐：昵称 12 字符宽、总分 4 位
                string line = $"{i + 1}. {PadDisplay(name, 12)} 总分 {e.TotalScore,4}  " +
                              $"金币 {e.CoinScore,3} / 击杀 {e.KillScore,3}  " +
                              $"{e.Kills}杀 {e.Deaths}死" +
                              (e.IsChampion ? "  冠军" : string.Empty);
                if (e.IsChampion) sb.AppendLine($"<color=#FFD24D>{line}</color>");
                else sb.AppendLine(line);
            }
            resultBody.text = sb.ToString();
            resultBody.fontSize = 16;
            resultBody.alignment = TextAnchor.UpperLeft;
            resultBody.rectTransform.sizeDelta = new Vector2(620f, 180f);
            resultBody.rectTransform.anchoredPosition = new Vector2(0f, -10f);
            resultRoot.SetActive(true);
            // 第 25 轮：结算期间定格战场（画面停住、连人机动作也不推进）+ 冻结输入，下一局 phase=1 自动解冻
            BattleFreeze.Set(true);
            var piNow = GetComponent<PlayerInput>();
            if (piNow != null) piNow.SetPaused(true);
            Debug.Log($"[排行榜] 第 {ev.RoundIndex} 局 champion={ev.ChampionId} rows={rows}");
        }

        /// <summary>按显示宽度补齐（中文按 2 列、ASCII 按 1 列），让排行榜昵称列对齐</summary>
        private static string PadDisplay(string s, int width)
        {
            if (s == null) s = string.Empty;
            int cols = 0;
            foreach (char c in s) cols += c > 127 ? 2 : 1;
            return cols >= width ? s : s + new string(' ', width - cols);
        }

        private void HandleRoundReset()
        {
            if (resultRoot != null) resultRoot.SetActive(false);
            var pi = GetComponent<PlayerInput>();
            if (pi != null) pi.SetPaused(false);
        }

        private void HandleKillAnnounce(string text, bool multiKill, int streak)
        {
            if (killAnnounceText == null) return;
            killAnnounceText.text = text;
            multiKillText.text = multiKill
                ? (streak == 2 ? "双杀" : streak == 3 ? "三杀" : "四杀")
                : string.Empty;
            multiKillText.fontSize = multiKill ? 44 : 22;
            killAnnounceTimer = KillAnnounceDuration;
            Debug.Log($"[播报] {text}{(multiKill ? "  " + multiKillText.text : "")}");
        }

        private void HandleBattleResult(BattleCombatController.BattleResult r)
        {
            if (resultRoot == null) return;
            // 第 19 轮：手动点「结算」显示「本局结束」不判胜负；判胜负触发的保留「胜利/失败」
            resultTitle.text = r.Manual ? "本局结束" : (r.Victory ? "胜利" : "失败");
            resultTitle.fontSize = 34; // 第 22 轮：恢复手动结算标题字号（排行榜会改为 24）
            resultTitle.color = r.Manual ? new Color(0.55f, 0.98f, 1f, 1f)
                : (r.Victory ? new Color(0.45f, 1f, 0.65f, 1f) : new Color(1f, 0.55f, 0.45f, 1f));
            resultBody.fontSize = BodySize; // 第 22 轮：恢复手动结算正文样式
            resultBody.alignment = TextAnchor.UpperCenter;
            resultBody.rectTransform.sizeDelta = new Vector2(620f, 180f);
            resultBody.rectTransform.anchoredPosition = new Vector2(0f, -34f);
            resultBody.text =
                $"击杀数：{r.Kills}\n" +
                $"死亡数：{r.Deaths}\n" +
                $"造成总伤害：{r.DamageDealt}\n" +
                $"承受总伤害：{r.DamageTaken}\n" +
                $"存活时长：{r.SurviveSeconds:F1} 秒";
            resultRoot.SetActive(true);
            Debug.Log($"[结算] {(r.Manual ? "本局结束" : (r.Victory ? "胜利" : "失败"))} 击杀={r.Kills} 死亡={r.Deaths} " +
                      $"造成={r.DamageDealt} 承受={r.DamageTaken} 存活={r.SurviveSeconds:F1}s");
        }

        private void UpdateVolumeBtn()
        {
            if (volumeBtn == null || volumeBtnText == null) return;
            volumeBtnText.text = soundMuted ? "音效 关" : "音效 开";
            volumeBtnText.color = soundMuted
                ? new Color(0.62f, 0.66f, 0.70f, 1f) : new Color(0.45f, 1f, 1f, 1f);
            ColorBlock cb = volumeBtn.colors;
            cb.normalColor = soundMuted
                ? new Color(0.12f, 0.13f, 0.15f, 0.92f) : new Color(0.08f, 0.22f, 0.26f, 0.95f);
            volumeBtn.colors = cb;
        }

        private void OnVolumeToggle()
        {
            soundMuted = !soundMuted;
            PlayerPrefs.SetInt(VolumeMuteKey, soundMuted ? 1 : 0);
            PlayerPrefs.Save();
            AudioManager.Ensure().SetMute(soundMuted);
            UpdateVolumeBtn();
        }

        private void Update()
        {
            if (combat == null) return;
            int flags = combat.LocalBuffFlags;
            if (flags != lastBuffFlags)
            {
                for (int b = 0; b < 4; b++)
                {
                    int bit = 1 << b;
                    if ((flags & bit) != 0 && (lastBuffFlags & bit) == 0) buffRemain[b] = 15f;
                    else if ((flags & bit) == 0) buffRemain[b] = 0f;
                }
                lastBuffFlags = flags;
            }
            for (int b = 0; b < 4; b++)
            {
                if (buffRemain[b] > 0f) buffRemain[b] = Mathf.Max(0f, buffRemain[b] - Time.deltaTime);
            }

            Refresh();
        }

        private void BuildUi()
        {
            root.gameObject.SetActive(false);

            Color flash = new Color(1f, 0.1f, 0.1f, 0f);
            flashTop = UGuiFactory.CreateImage(root, "FlashTop", flash,
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 40f), new Vector2(0, -20f)).rectTransform;
            flashBottom = UGuiFactory.CreateImage(root, "FlashBottom", flash,
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 40f), new Vector2(0, 20f)).rectTransform;
            flashLeft = UGuiFactory.CreateImage(root, "FlashLeft", flash,
                new Vector2(0, 0), new Vector2(0, 1), new Vector2(40f, 0), new Vector2(20f, 0)).rectTransform;
            flashRight = UGuiFactory.CreateImage(root, "FlashRight", flash,
                new Vector2(1, 0), new Vector2(1, 1), new Vector2(40f, 0), new Vector2(-20f, 0)).rectTransform;

            // ---- 左上：血条 + 三行战斗 Text + 第 22 轮两行（倒计时 / 积分） ----
            topLeftPanel = UGuiFactory.CreateImage(root, "TopLeftPanel", new Color(0f, 0f, 0f, 0.72f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(320f, 196f), new Vector2(12f, -12f)).rectTransform;

            UGuiFactory.CreateImage(topLeftPanel, "HpBorder", new Color(0.75f, 0.12f, 0.15f, 1f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(264f, 26f), new Vector2(Pad, -Pad));
            UGuiFactory.CreateImage(topLeftPanel, "HpBase", new Color(0.15f, 0.06f, 0.08f, 1f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(260f, 22f), new Vector2(Pad + 2f, -Pad - 2f));
            hpFill = UGuiFactory.CreateImage(topLeftPanel, "HpFill", new Color(0.25f, 0.92f, 0.38f, 1f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(260f, 22f), new Vector2(Pad + 2f, -Pad - 2f)).rectTransform;

            float top = -(Pad + 22f + 8f);
            hpText = UGuiFactory.CreateText(topLeftPanel, "HpText", "HP 100/100", BodySize, Green,
                TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(0, 1), new Vector2(300f, LineH),
                new Vector2(Pad, top));
            classKillsText = UGuiFactory.CreateText(topLeftPanel, "ClassKillsText", "战士 · 击杀 0 · 分数 0", BodySize, Primary,
                TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(0, 1), new Vector2(300f, LineH),
                new Vector2(Pad, top - (LineH + LineGap)));
            buffText = UGuiFactory.CreateText(topLeftPanel, "BuffText", "Buff: 无", BodySize, Mint,
                TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(0, 1), new Vector2(300f, LineH),
                new Vector2(Pad, top - 2f * (LineH + LineGap)));
            // 第 22 轮：倒计时行与本局积分行
            matchStateText = UGuiFactory.CreateText(topLeftPanel, "MatchStateText", "本局 03:00", BodySize, Cyan,
                TextAnchor.UpperLeft, new Vector2(0, 1), new Vector2(0, 1), new Vector2(340f, LineH),
                new Vector2(Pad, top - 3f * (LineH + LineGap)));
            matchScoreText = UGuiFactory.CreateText(topLeftPanel, "MatchScoreText", "积分 0（金币 0 / 击杀 0）", BodySize,
                new Color(1f, 0.85f, 0.35f, 1f), TextAnchor.UpperLeft,
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(340f, LineH),
                new Vector2(Pad, top - 4f * (LineH + LineGap)));

            // ---- 右上：四条独立一行、右对齐 ----
            topRightPanel = UGuiFactory.CreateImage(root, "TopRightPanel", new Color(0f, 0f, 0f, 0.72f),
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(230f, 140f), new Vector2(-12f, -68f)).rectTransform;
            string[] rightNames = { "RightRoom", "RightOnline", "RightEntity", "RightFps" };
            for (int i = 0; i < 4; i++)
            {
                rightLines[i] = UGuiFactory.CreateText(topRightPanel, rightNames[i], "", BodySize,
                    i == 0 ? Cyan : Primary, TextAnchor.UpperRight,
                    new Vector2(0, 1), new Vector2(0, 1), new Vector2(300f, LineH),
                    new Vector2(Pad, -(Pad + i * (LineH + LineGap))));
            }

            // ---- 底部中央：4 格技能栏 ----
            const float slotW = 130f, slotH = 68f, slotGap = 10f;
            float totalW = slotW * 4f + slotGap * 3f;
            float x0 = (Screen.width - totalW) * 0.5f;
            RectTransform bar = UGuiFactory.CreateRect(root, "SkillBar",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f),
                new Vector2(totalW, slotH), new Vector2(0f, 16f + slotH * 0.5f));
            for (int i = 0; i < 4; i++)
            {
                float sx = -totalW * 0.5f + slotW * 0.5f + i * (slotW + slotGap);
                slotBg[i] = UGuiFactory.CreateImage(bar, "SlotBg_" + i, new Color(0.06f, 0.12f, 0.15f, 0.85f),
                    new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(slotW, slotH),
                    new Vector2(sx, 0f)).rectTransform;
                slotFill[i] = UGuiFactory.CreateImage(bar, "SlotCd_" + i, new Color(0.2f, 0.65f, 0.8f, 0.35f),
                    new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(slotW - 4f, 0f),
                    new Vector2(sx, 2f)).rectTransform;
                slotText[i] = UGuiFactory.CreateText(bar, "SlotText_" + i, "", BodySize, Cyan,
                    TextAnchor.MiddleCenter, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                    new Vector2(slotW, slotH), new Vector2(sx, 0f));
            }

            // ---- 中央提示与底部反馈 ----
            centerText = UGuiFactory.CreateText(root, "CenterText", "", TitleSize,
                new Color(1f, 0.9f, 0.4f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, 60f), new Vector2(0, -1080f * 0.35f));
            feedbackText = UGuiFactory.CreateText(root, "FeedbackText", "", BodySize,
                Primary, TextAnchor.MiddleCenter,
                new Vector2(0, 0), new Vector2(1, 0), new Vector2(0, 34f), new Vector2(0, 110f));

            // ---- 任务 E：右上角音量切换按钮（位于右上信息块下方，不遮挡 ≡ 按钮） ----
            volumeBtn = UGuiFactory.CreateButton(root, "VolumeBtn", "音效 开", BodySize,
                new Vector2(130f, 38f), new Vector2(-12f, -216f), OnVolumeToggle, new Vector2(1f, 1f));
            volumeBtnText = volumeBtn.GetComponentInChildren<Text>();

            // 结算入口按钮（手动结束本局查看结算；本地死亡也会自动弹出结算）
            UGuiFactory.CreateButton(root, "ResultBtn", "结算", BodySize,
                new Vector2(130f, 36f), new Vector2(-12f, -262f), OnManualResult, new Vector2(1f, 1f));

            // ---- 任务 C：屏幕上方中央击杀播报 + 连杀 ----
            killBannerRoot = UGuiFactory.CreateRect(root, "KillBannerRoot",
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f),
                new Vector2(900f, 130f), new Vector2(0f, -24f));
            killAnnounceText = UGuiFactory.CreateText(killBannerRoot, "KillAnnounceText", "", TitleSize,
                new Color(0.95f, 0.98f, 1f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(900f, 44f), new Vector2(0f, -8f));
            multiKillText = UGuiFactory.CreateText(killBannerRoot, "MultiKillText", "", 22,
                new Color(1f, 0.72f, 0.24f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(900f, 64f), new Vector2(0f, -52f));
            killBannerRoot.gameObject.SetActive(false);

            // ---- 任务 D：居中结算卡片（默认隐藏，不遮挡操作） ----
            resultRoot = new GameObject("ResultRoot", typeof(RectTransform));
            resultRoot.transform.SetParent(root, false);
            RectTransform rr = resultRoot.GetComponent<RectTransform>();
            rr.anchorMin = Vector2.zero; rr.anchorMax = Vector2.one;
            rr.sizeDelta = Vector2.zero; rr.anchoredPosition = Vector2.zero;
            // 第 18 轮：结算遮罩加深到 60%，并补一行"对局已暂停"说明，
            // 让玩家明确战场已定格（服务端 bot 仍在线，但客户端表现层已冻结）
            RectTransform resultDim = UGuiFactory.CreateImage(rr, "ResultDim", new Color(0f, 0f, 0f, 0.6f),
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero).rectTransform;
            UGuiFactory.CreateText(resultDim, "ResultPauseHint", "对局已暂停 · 点「再来一局」继续", 24,
                new Color(0.8f, 0.95f, 1f, 0.95f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(1000f, 40f), new Vector2(0f, 120f));
            RectTransform card = UGuiFactory.CreateImage(rr, "ResultCardBorder", new Color(0.35f, 0.85f, 1f, 0.95f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(664f, 444f), Vector2.zero).rectTransform; // 第 22 轮：加宽以容纳排行榜列
            UGuiFactory.CreateImage(card, "ResultCardBg", new Color(0.02f, 0.04f, 0.07f, 0.95f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(660f, 440f), Vector2.zero);
            UGuiFactory.CreateText(card, "ResultHeader", "战斗结算", 28,
                new Color(0.55f, 0.98f, 1f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(600f, 48f), new Vector2(0f, 170f));
            resultTitle = UGuiFactory.CreateText(card, "ResultWinLose", "", 34,
                new Color(0.45f, 1f, 0.65f, 1f), TextAnchor.MiddleCenter,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(620f, 56f), new Vector2(0f, 118f));
            resultBody = UGuiFactory.CreateText(card, "ResultBody", "", BodySize,
                Primary, TextAnchor.UpperCenter,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(620f, 180f), new Vector2(0f, -34f));
            resultBody.supportRichText = true; // 第 22 轮：排行榜冠军行金色高亮需要富文本
            UGuiFactory.CreateButton(card, "BtnRematch", "再来一局", TitleSize,
                new Vector2(200f, 50f), new Vector2(-112f, -160f), OnRematch);
            UGuiFactory.CreateButton(card, "BtnBackMenu", "返回主菜单", TitleSize,
                new Vector2(200f, 50f), new Vector2(112f, -160f), OnBackToMenu);
            resultRoot.SetActive(false);
            LayoutTopLeft(); // 第 22 轮：按包含倒计时/积分在内的五行实测左上初始尺寸
        }

        private void OnManualResult()
        {
            if (combat != null) combat.TriggerResult();
        }

        private void OnRematch()
        {
            if (resultRoot != null) resultRoot.SetActive(false);
            if (combat != null)
            {
                combat.RestartRound(); // 清零统计、恢复输入
                // 第 19 轮：解冻当帧吞掉点击「再来一局」的鼠标左键，避免被 HandleInput 当成一次攻击
                combat.SuppressMouseAttackOneFrame();
            }
            // 直接重开一局人机对战：重新建房，服务端会销毁旧房间并重建 bot（初始位置+满血）
            SimpleDemoPanel panel = FindObjectOfType<SimpleDemoPanel>();
            RoomManager rm = roomManager != null ? roomManager : GetComponent<RoomManager>();
            if (panel != null && rm != null) panel.RestartSoloRound(rm);
            Debug.Log("[结算] 再来一局");
        }

        private void OnBackToMenu()
        {
            if (resultRoot != null) resultRoot.SetActive(false);
            SimpleDemoPanel panel = FindObjectOfType<SimpleDemoPanel>();
            if (panel != null) panel.ReturnToMenu();
            Debug.Log("[结算] 返回主菜单");
        }

        private void Refresh()
        {
            // 主菜单显示期间强制隐藏 HUD，避免返回主菜单后残留血条/技能栏
            bool show = combat != null && combat.InBattle && !MainMenuUI.IsMenuVisible;
            if (root.gameObject.activeSelf != show) root.gameObject.SetActive(show);
            if (!show) return;

            DrawHitFlash();
            DrawTopLeft();
            DrawTopRight();
            DrawSkillBar();
            DrawCenter();
            DrawFeedback();
            DrawKillAnnounce();
        }

        private void DrawKillAnnounce()
        {
            if (killBannerRoot == null) return;
            if (killAnnounceTimer <= 0f)
            {
                if (killBannerRoot.gameObject.activeSelf) killBannerRoot.gameObject.SetActive(false);
                return;
            }
            killAnnounceTimer -= Time.deltaTime;
            if (!killBannerRoot.gameObject.activeSelf) killBannerRoot.gameObject.SetActive(true);
            // 淡入 0~0.25s、停留 1.5s、淡出最后 0.25s
            float elapsed = KillAnnounceDuration - killAnnounceTimer;
            float a = Mathf.Clamp01(elapsed / KillFade);
            a = Mathf.Min(a, Mathf.Clamp01(killAnnounceTimer / KillFade));
            Color ca = killAnnounceText.color; ca.a = a; killAnnounceText.color = ca;
            Color cm = multiKillText.color; cm.a = a; multiKillText.color = cm;
        }

        private void DrawHitFlash()
        {
            float rem = combat.HitFlashRemaining;
            float a = rem > 0f ? Mathf.Clamp01(rem / 0.15f) * 0.35f : 0f;
            Color c = new Color(1f, 0.1f, 0.1f, a);
            flashTop.GetComponent<Image>().color = c;
            flashBottom.GetComponent<Image>().color = c;
            flashLeft.GetComponent<Image>().color = c;
            flashRight.GetComponent<Image>().color = c;
        }

        private void DrawTopLeft()
        {
            float ratio = Mathf.Clamp01((float)combat.LocalHp / Mathf.Max(1, combat.LocalMaxHp));
            hpFill.sizeDelta = new Vector2(260f * ratio, 22f);
            hpText.text = $"HP {combat.LocalHp}/{combat.LocalMaxHp}";

            string line2 = $"{combat.ClassName} · 击杀 {combat.LocalKills} · 分数 {combat.LocalScore}";
            if (line2 != lastLeft2)
            {
                lastLeft2 = line2;
                classKillsText.text = line2;
                LayoutTopLeft();
            }
            string line3 = BuildBuffLine();
            if (line3 != lastLeft3)
            {
                lastLeft3 = line3;
                buffText.text = line3;
                LayoutTopLeft();
            }
            // 第 22 轮：倒计时行（剩余 <30 秒变红，phase=2 显示「本局结束」）
            if (matchPhase == 2)
            {
                matchStateText.text = "本局结束";
                matchStateText.color = new Color(1f, 0.8f, 0.35f, 1f);
            }
            else
            {
                int sec = Mathf.Max(0, matchRemainMs / 1000);
                matchStateText.text = $"本局 {sec / 60:D2}:{sec % 60:D2}";
                bool urgent = matchRemainMs > 0 && matchRemainMs < 30000;
                matchStateText.color = urgent ? new Color(1f, 0.32f, 0.32f, 1f) : Cyan;
            }
            // 第 22 轮：本局积分行（取我方 PlayerState 的 total/coin/kill score）
            matchScoreText.text = $"积分 {combat.LocalTotalScore}（金币 {combat.LocalCoinScore} / 击杀 {combat.LocalKillScore}）";
        }

        /// <summary>用 preferredWidth/Height 实测左上五行所需面板尺寸，保证不裁切</summary>
        private void LayoutTopLeft()
        {
            Vector2 need = UGuiFactory.MeasurePanel(BodySize, Pad, LineGap,
                hpText, classKillsText, buffText, matchStateText, matchScoreText);
            float w = Mathf.Max(260f + Pad * 2f, need.x);
            float h = Pad + 22f + 8f + (LineH * 5f + LineGap * 4f) + Pad;
            topLeftPanel.sizeDelta = new Vector2(w, h);
            // 各行文字宽度同步到面板可用宽度，长 Buff 行也不会被裁
            hpText.rectTransform.sizeDelta = new Vector2(w - Pad * 2f, LineH);
            classKillsText.rectTransform.sizeDelta = new Vector2(w - Pad * 2f, LineH);
            buffText.rectTransform.sizeDelta = new Vector2(w - Pad * 2f, LineH);
            matchStateText.rectTransform.sizeDelta = new Vector2(w - Pad * 2f, LineH);
            matchScoreText.rectTransform.sizeDelta = new Vector2(w - Pad * 2f, LineH);
        }

        private string BuildBuffLine()
        {
            var sb = new System.Text.StringBuilder();
            if ((combat.LocalBuffFlags & 1) != 0) sb.Append($"[移速+40% {Mathf.CeilToInt(buffRemain[0])}s] ");
            if ((combat.LocalBuffFlags & 2) != 0) sb.Append($"[攻速+30% {Mathf.CeilToInt(buffRemain[1])}s] ");
            if ((combat.LocalBuffFlags & 4) != 0) sb.Append($"[回血+5/s {Mathf.CeilToInt(buffRemain[2])}s] ");
            if ((combat.LocalBuffFlags & 8) != 0) sb.Append($"[减速 {Mathf.CeilToInt(buffRemain[3])}s]");
            return sb.Length == 0 ? "Buff: 无" : sb.ToString();
        }

        private void DrawTopRight()
        {
            string room = roomManager != null && !string.IsNullOrEmpty(roomManager.CurrentRoomId)
                ? roomManager.CurrentRoomId : "无";
            int online = roomManager != null ? roomManager.Players.Count : 0;
            int entities = entityManager != null ? entityManager.ActiveCount : 0;
            string[] lines =
            {
                $"房间号：{room}",
                $"在线人数：{online}",
                $"场上实体：{entities}",
                $"FPS：{combat.Fps:F0}   Ping：{combat.PingMs} ms",
            };
            bool dirty = false;
            for (int i = 0; i < 4; i++)
            {
                if (lines[i] != lastRight[i])
                {
                    lastRight[i] = lines[i];
                    rightLines[i].text = lines[i];
                    dirty = true;
                }
            }
            if (dirty)
            {
                Vector2 need = UGuiFactory.MeasurePanel(BodySize, Pad, LineGap, rightLines);
                topRightPanel.sizeDelta = new Vector2(need.x, need.y);
                for (int i = 0; i < 4; i++)
                {
                    rightLines[i].rectTransform.sizeDelta = new Vector2(need.x - Pad * 2f, LineH);
                }
            }
        }

        private void DrawSkillBar()
        {
            string[] keys = { "J", "J长按", "Space", "K" };
            string[] names = { "轻击", "重击", "突进", combat.SkillName };
            for (int slot = 1; slot <= 4; slot++)
            {
                float cd = combat.CooldownOf(slot);
                float dur = Mathf.Max(0.01f, combat.DurationOf(slot));
                bool cooling = cd > 0.01f;

                slotBg[slot - 1].GetComponent<Image>().color = cooling
                    ? new Color(0.05f, 0.06f, 0.08f, 0.78f) : new Color(0.06f, 0.12f, 0.15f, 0.85f);
                float progress = cooling ? Mathf.Clamp01(1f - cd / dur) : 0f;
                slotFill[slot - 1].sizeDelta = new Vector2(126f, 64f * progress);

                string text = cooling ? $"{keys[slot - 1]} {names[slot - 1]}\n{cd:F1}s"
                                      : $"{keys[slot - 1]} {names[slot - 1]}\n就绪";
                slotText[slot - 1].text = text;
                slotText[slot - 1].color = cooling
                    ? new Color(0.7f, 0.75f, 0.8f, 1f) : Cyan;
            }
        }

        private void DrawCenter()
        {
            string banner = combat.LocalDead ? "复活中..." : combat.CenterBanner;
            if (string.IsNullOrEmpty(banner) && combat.StandingZoneId >= 0 && combat.LocalAlive)
            {
                float shown = Mathf.Min(combat.StandingSeconds, BattleCombatController.CaptureSeconds);
                banner = $"占领中 {shown:F1}/{BattleCombatController.CaptureSeconds:F1}s";
            }
            centerText.text = banner ?? string.Empty;
            centerText.color = combat.LocalDead ? new Color(1f, 0.9f, 0.4f, 1f)
                : new Color(0.4f, 1f, 1f, 1f);
        }

        private void DrawFeedback()
        {
            if (combat.FeedbackTimer <= 0f || string.IsNullOrEmpty(combat.FeedbackText))
            {
                feedbackText.text = string.Empty;
                return;
            }
            Color c = combat.FeedbackColor;
            c.a = Mathf.Clamp01(combat.FeedbackTimer / 0.4f);
            feedbackText.color = c;
            feedbackText.text = combat.FeedbackText;
        }
    }
}
