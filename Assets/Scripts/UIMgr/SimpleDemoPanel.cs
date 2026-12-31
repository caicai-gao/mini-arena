// ============================================================================
// SimpleDemoPanel.cs —— 战斗内右侧联机面板（UGUI + 内置 Arial）
//
// 第 13 轮改动：
//   * 不再在 Start 自动连接/登录/建房；连接流程由 MainMenuUI 选模式后调用 StartFlow 触发；
//   * 面板内所有 Text 统一 Overflow、不自适应、内置 Arial，尺寸按 preferredWidth/Height 实测；
//   * 底部操作提示完整可见、底部留 12px，总高不超过屏幕 80%，超出时内容区 ScrollRect 滚动；
//   * 新增「返回主菜单」「退出游戏」按钮；
//   * 保留房间/职业/账号等原有联机调试能力（全部复用现有 NetClient / RoomManager）。
// ============================================================================

using System.Text;
using Game.Battle;
using Game.Net;
using Game.Protocol;
using Game.Room;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UIMgr
{
    /// <summary>战斗内联机侧栏：挂在 NetClient + RoomManager 同一个物体上即可</summary>
    public class SimpleDemoPanel : MonoBehaviour
    {
        private const int BodySize = 18;
        private const int TitleSize = 22;
        private const float Pad = 12f;
        private const float LineGap = 4f;
        private const float LineScale = 1.4f;
        private const float LineH = BodySize * LineScale;
        private const float TitleH = 30f;
        private static readonly Vector2 TopLeft = new Vector2(0f, 1f);
        private static readonly Vector2 BottomLeft = new Vector2(0f, 0f);
        private static readonly Vector2 TopRight = new Vector2(1f, 1f);

        private static readonly Color Primary = new Color(0.90f, 0.95f, 1f, 1f);
        private static readonly Color Cyan = new Color(0.45f, 1f, 1f, 1f);
        private static readonly Color Mint = new Color(0.45f, 1f, 0.85f, 1f);

        #region Inspector 配置

        [Header("依赖（留空自动从本物体查找）")]
        [SerializeField] private NetClient netClient;
        [SerializeField] private RoomManager roomManager;
        [SerializeField] private PlayerEntityManager entityManager;

        [Header("登录参数")]
        [SerializeField] private string account = "alice";
        [SerializeField] private string password = "123456";

        [Header("加入房间")]
        [SerializeField] private string targetRoomId = "";
        [Tooltip("发出加入请求后等待广播的时间，超时即提示加入失败")]
        [SerializeField] private float joinTimeoutSeconds = 2f;

        [Tooltip("登录成功后等待 1 秒自动发送建房请求；仅在 StartFlow 启动的流程内生效")]
        [SerializeField] private bool autoCreateRoomAfterLogin = true;

        #endregion

        #region 运行时状态

        private long playerId;
        private string status = "未连接";
        private float pendingJoinTime = -1f;
        private string pendingJoinRoomId;
        private readonly StringBuilder sb = new StringBuilder();
        private float smoothedFps = 60f;
        private bool panelExpanded;
        private bool flowActive;              // 是否由主菜单启动过连接流程
        private float pendingAutoCreateTime = -1f;
        private const float AutoCreateRoomDelay = 1f;
        private float autoConnectStartTime = -1f;
        private const float AutoConnectTimeout = 3f;
        private bool autoConnectWarned;
        private bool hasConnectedOnce;

        // UGUI 引用
        private RectTransform root;
        private RectTransform sidePanel;
        private RectTransform content;
        private RectTransform contentViewport;
        private Text statusText, flowText, combatText, roomText, playersText, runtimeText, hintText;
        private InputField accountInput, passwordInput, joinInput;
        private Button connectBtn;

        #endregion

        #region 生命周期

        private void Awake()
        {
            if (netClient == null) netClient = GetComponent<NetClient>();
            if (roomManager == null) roomManager = GetComponent<RoomManager>();
            if (entityManager == null) entityManager = GetComponent<PlayerEntityManager>();
            // 已存在的场景未挂主菜单时，运行时补挂到 NetManager（进 Play 只显示主菜单）
            if (GetComponent<MainMenuUI>() == null) gameObject.AddComponent<MainMenuUI>();
        }

        private void Start()
        {
            if (netClient == null || roomManager == null)
            {
                Debug.LogError("[SimpleDemoPanel] 缺少 NetClient 或 RoomManager，面板不可用");
                enabled = false;
                return;
            }
            roomManager.Bind(netClient);

            netClient.OnConnected += HandleConnected;
            netClient.OnDisconnected += HandleDisconnected;
            netClient.OnLoginRsp += HandleLoginRsp;
            roomManager.OnCreateRoomRsp += HandleCreateRoomRsp;
            roomManager.OnRoomPlayerList += HandleRoomPlayerList;

            BuildUi();
            if (root != null) root.gameObject.SetActive(false); // 主菜单阶段不显示
        }

        private void OnDestroy()
        {
            if (netClient != null)
            {
                netClient.OnConnected -= HandleConnected;
                netClient.OnDisconnected -= HandleDisconnected;
                netClient.OnLoginRsp -= HandleLoginRsp;
            }
            if (roomManager != null)
            {
                roomManager.OnCreateRoomRsp -= HandleCreateRoomRsp;
                roomManager.OnRoomPlayerList -= HandleRoomPlayerList;
            }
        }

        private void Update()
        {
            if (root == null || !root.gameObject.activeSelf) return;

            if (Input.GetKeyDown(KeyCode.Tab)) panelExpanded = !panelExpanded;
            if (Input.GetKeyDown(KeyCode.Escape)) panelExpanded = false;

            if (Input.GetKeyDown(KeyCode.Alpha1)) SelectClass(1);
            if (Input.GetKeyDown(KeyCode.Alpha2)) SelectClass(2);
            if (Input.GetKeyDown(KeyCode.Alpha3)) SelectClass(3);
            if (Input.GetKeyDown(KeyCode.Alpha4)) SelectClass(4);

            if (pendingJoinTime > 0f && Time.realtimeSinceStartup - pendingJoinTime > joinTimeoutSeconds)
            {
                pendingJoinTime = -1f;
                status = $"加入失败：房间 {pendingJoinRoomId} 不存在或已满";
            }

            if (autoConnectStartTime > 0f && !hasConnectedOnce
                && Time.realtimeSinceStartup - autoConnectStartTime > AutoConnectTimeout)
            {
                autoConnectStartTime = -1f;
                WarnAutoConnectFailed();
            }

            if (pendingAutoCreateTime > 0f && Time.realtimeSinceStartup >= pendingAutoCreateTime)
            {
                pendingAutoCreateTime = -1f;
                if (netClient != null && netClient.IsConnected
                    && string.IsNullOrEmpty(roomManager.CurrentRoomId))
                {
                    roomManager.SendCreateRoom();
                    status = "自动建房中...";
                }
            }

            float instantFps = Time.deltaTime > 0.0001f ? 1f / Time.deltaTime : 60f;
            smoothedFps = Mathf.Lerp(smoothedFps, instantFps, 0.1f);
            sidePanel.gameObject.SetActive(panelExpanded);
            if (panelExpanded) Refresh();
        }

        #endregion

        #region 主菜单调用入口

        /// <summary>
        /// 由 MainMenuUI 在选定模式后调用：解析 "host:port"，驱动连接 -> 登录 -> 建房。
        /// 这是本面板唯一的连接发起入口，Start 不再自动连接。
        /// </summary>
        public void StartFlow(string serverAddr, string userName)
        {
            string host = "127.0.0.1";
            int port = 8888;
            if (!string.IsNullOrEmpty(serverAddr))
            {
                int colon = serverAddr.LastIndexOf(':');
                if (colon > 0)
                {
                    host = serverAddr.Substring(0, colon).Trim();
                    int.TryParse(serverAddr.Substring(colon + 1).Trim(), out port);
                    if (port <= 0) port = 8888;
                }
                else host = serverAddr.Trim();
            }
            account = string.IsNullOrEmpty(userName) ? "alice" : userName;

            flowActive = true;
            hasConnectedOnce = false;
            autoConnectWarned = false;
            autoConnectStartTime = Time.realtimeSinceStartup;
            status = "正在连接服务器...";
            panelExpanded = false;

            if (root != null) root.gameObject.SetActive(true);
            if (accountInput != null) accountInput.text = account;
            netClient.Connect(host, port);
        }

        /// <summary>
        /// 再来一局：不回主菜单，直接重新建房。
        /// 服务端 createRoom 会先 leaveRoom（销毁旧房间与旧 bot、清竞技场状态），
        /// 再建新房间并 spawnBot（bot 回到初始位置与满血），玩家也回出生点满血。
        /// </summary>
        public void RestartSoloRound(RoomManager rm)
        {
            RoomManager room = rm != null ? rm : roomManager;
            if (room == null || netClient == null || !netClient.IsConnected) return;
            panelExpanded = false;
            room.SendCreateRoom();
        }

        /// <summary>返回主菜单：断开连接、重置流程并通知 MainMenuUI</summary>
        public void ReturnToMenu()
        {
            flowActive = false;
            pendingAutoCreateTime = -1f;
            panelExpanded = false;
            netClient.Disconnect();
            status = "未连接";
            if (root != null) root.gameObject.SetActive(false);
            var pi = GetComponent<PlayerInput>();
            if (pi != null) pi.SetPaused(false);
            var combat = GetComponent<BattleCombatController>();
            if (combat != null) combat.RestartRound();

            MainMenuUI menu = FindObjectOfType<MainMenuUI>();
            if (menu != null) menu.ReturnFromBattle();
        }

        private void OnReturnToMenu() => ReturnToMenu();

        /// <summary>退出游戏：编辑器内停止 Play，打包后退出进程</summary>
        private void OnQuitGame()
        {
            Debug.Log("[主菜单] 退出游戏");
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        #endregion

        #region 网络回调

        private void WarnAutoConnectFailed()
        {
            if (!flowActive || autoConnectWarned) return;
            autoConnectWarned = true;
            status = "连接失败（请确认服务端已启动）";
            Debug.LogWarning("[SimpleDemoPanel] 连接 127.0.0.1:8888 失败，请确认 Netty 服务端已启动（仅提示一次，不自动重试）");
        }

        private void HandleConnected()
        {
            hasConnectedOnce = true;
            autoConnectStartTime = -1f;
            status = "已连接，正在登录...";
            netClient.SendLogin(account, password);
        }

        private void HandleDisconnected()
        {
            playerId = 0;
            pendingAutoCreateTime = -1f;
            status = "连接已断开";
            if (!hasConnectedOnce) WarnAutoConnectFailed();
        }

        private void HandleLoginRsp(LoginRsp rsp)
        {
            if (rsp.Code == 0)
            {
                playerId = rsp.PlayerId;
                status = $"登录成功，playerId={playerId}";
                if (flowActive && autoCreateRoomAfterLogin && playerId > 0)
                {
                    if (!string.IsNullOrEmpty(roomManager.CurrentRoomId)) status = "已在房间中";
                    else pendingAutoCreateTime = Time.realtimeSinceStartup + AutoCreateRoomDelay;
                }
            }
            else status = $"登录失败：{rsp.Message}（code={rsp.Code}）";
        }

        private void HandleCreateRoomRsp(CreateRoomRsp rsp)
        {
            status = rsp.Code == 0
                ? $"创建成功，房间号 {rsp.RoomId}"
                : $"创建失败：{rsp.Message}（code={rsp.Code}）";
        }

        private void HandleRoomPlayerList(RoomPlayerListBroadcast broadcast)
        {
            if (pendingJoinTime > 0f && broadcast.RoomId == pendingJoinRoomId)
            {
                pendingJoinTime = -1f;
                status = $"加入成功，房间 {broadcast.RoomId}";
            }
        }

        private void SelectClass(int classId)
        {
            BattleCombatController ctrl = GetComponent<BattleCombatController>();
            if (ctrl != null)
            {
                ctrl.SelectClass(classId);
                status = $"已选择职业：{Game.Battle.ClassConfigView.NameOf(classId)}";
            }
        }

        #endregion

        #region UGUI 构建与刷新

        private void BuildUi()
        {
            root = UGuiFactory.EnsureCanvas(gameObject, "DemoPanelCanvas", 50);
            for (int i = root.childCount - 1; i >= 0; i--)
                Destroy(root.GetChild(i).gameObject);

            // 右上角 ≡ 小按钮（战斗中默认收起，仅留此按钮）
            UGuiFactory.CreateButton(root, "ToggleBtn", "≡", TitleSize,
                new Vector2(48f, 48f), new Vector2(-12f, -12f),
                () => panelExpanded = !panelExpanded, TopRight);

            // 右侧联机面板：右上角定位，宽度按实测，高度 <= 屏幕 80%
            sidePanel = UGuiFactory.CreateImage(root, "SidePanel", new Color(0f, 0f, 0f, 0.92f),
                TopRight, TopRight, new Vector2(340f, 600f), new Vector2(-12f, -68f)).rectTransform;
            sidePanel.gameObject.SetActive(false);

            UGuiFactory.CreateText(sidePanel, "Title", "联机面板  (Tab/Esc 收起)", TitleSize,
                Cyan, TextAnchor.UpperLeft, TopLeft, TopLeft,
                new Vector2(360f, TitleH), new Vector2(Pad, -Pad));

            // 可滚动内容区（面板总高超出 80% 时滚动，不被裁）
            contentViewport = UGuiFactory.CreateRect(sidePanel, "Viewport",
                TopLeft, TopLeft, TopLeft, new Vector2(316f, 300f), new Vector2(Pad, -(Pad + TitleH)));
            contentViewport.gameObject.AddComponent<RectMask2D>();
            ScrollRect scroll = contentViewport.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;

            content = UGuiFactory.CreateRect(contentViewport, "Content",
                TopLeft, TopLeft, TopLeft, new Vector2(316f, 300f), Vector2.zero);
            scroll.content = content;
            scroll.viewport = contentViewport;

            float y = -Pad;
            const float cw = 292f;
            statusText = AddLine(content, "StatusLine", "", y, BodySize, Primary); y -= LineH + LineGap;
            combatText = AddLine(content, "CombatLine", "", y, BodySize, Cyan); y -= LineH + LineGap;
            flowText = AddLine(content, "FlowLine", "", y, BodySize, Mint); y -= LineH + LineGap;

            UGuiFactory.CreateText(content, "ClassLabel", "选择职业（或按 1/2/3/4）：", BodySize, Primary,
                TextAnchor.UpperLeft, TopLeft, TopLeft, new Vector2(cw, LineH), new Vector2(Pad, y));
            y -= LineH + LineGap;
            for (int c = 1; c <= 4; c++)
            {
                int cid = c;
                UGuiFactory.CreateButton(content, "ClassBtn_" + c, ClassConfigView.NameOf(c), BodySize,
                    new Vector2(68f, 30f), new Vector2(Pad + (c - 1) * 74f, y),
                    () => SelectClass(cid), TopLeft);
            }
            y -= 34f + LineGap;

            connectBtn = UGuiFactory.CreateButton(content, "ConnectBtn", "断开连接", BodySize,
                new Vector2(cw, 30f), new Vector2(Pad, y), () =>
                {
                    if (netClient.IsConnected) netClient.Disconnect();
                    else StartFlow($"{netClient.Host}:{netClient.Port}", account);
                }, TopLeft);
            y -= 34f + LineGap;

            UGuiFactory.CreateText(content, "AccountLabel", "账号 / 密码", BodySize, Primary,
                TextAnchor.UpperLeft, TopLeft, TopLeft, new Vector2(cw, LineH), new Vector2(Pad, y));
            y -= LineH + LineGap;
            accountInput = UGuiFactory.CreateInput(content, "AccountInput", account, "账号",
                BodySize, new Vector2(136f, 32f), new Vector2(Pad, y), TopLeft);
            passwordInput = UGuiFactory.CreateInput(content, "PasswordInput", password, "密码",
                BodySize, new Vector2(136f, 32f), new Vector2(Pad + 152f, y), TopLeft);
            y -= 36f + LineGap;

            UGuiFactory.CreateButton(content, "ReloginBtn", "重新登录", BodySize,
                new Vector2(cw, 30f), new Vector2(Pad, y), () =>
                {
                    account = accountInput.text;
                    password = passwordInput.text;
                    if (netClient.IsConnected) netClient.SendLogin(account, password);
                }, TopLeft);
            y -= 34f + LineGap;

            UGuiFactory.CreateButton(content, "CreateRoomBtn", "创建房间", BodySize,
                new Vector2(104f, 30f), new Vector2(Pad, y), () =>
                {
                    if (netClient.IsConnected) { roomManager.SendCreateRoom(); status = "正在创建房间..."; }
                }, TopLeft);
            joinInput = UGuiFactory.CreateInput(content, "JoinInput", targetRoomId, "房间号",
                BodySize, new Vector2(96f, 32f), new Vector2(Pad + 112f, y), TopLeft);
            UGuiFactory.CreateButton(content, "JoinRoomBtn", "加入", BodySize,
                new Vector2(64f, 30f), new Vector2(Pad + 216f, y), () =>
                {
                    string rid = (joinInput.text ?? string.Empty).Trim();
                    if (!netClient.IsConnected) status = "请先连接服务器";
                    else if (rid.Length == 0) status = "请先输入房间号";
                    else
                    {
                        roomManager.SendJoinRoom(rid);
                        pendingJoinRoomId = rid;
                        pendingJoinTime = Time.realtimeSinceStartup;
                        status = $"正在加入房间 {rid}...";
                    }
                }, TopLeft);
            y -= 36f + LineGap;

            roomText = AddLine(content, "RoomLine", "", y, BodySize, Cyan); y -= LineH + LineGap;
            AddLine(content, "PlayersLabel", "房间玩家（昵称 / 是否是我）：", y, BodySize, Primary); y -= LineH + LineGap;
            playersText = AddLine(content, "PlayersLine", "", y, BodySize, Primary); y -= LineH * 2f + LineGap;
            runtimeText = AddLine(content, "RuntimeLine", "", y, BodySize, Primary); y -= LineH + LineGap;
            hintText = AddLine(content, "HintLine", "", y, BodySize, Mint);

            content.sizeDelta = new Vector2(cw, -y + LineH + Pad);

            // ---- 底部固定区：完整操作提示 + 返回主菜单 + 退出游戏，贴底边并留 12px ----
            string[] tips =
            {
                "WASD 移动 / J 轻击",
                "长按J 重击 / Space 突进",
                "K 技能 / 1-4 换职业",
                "Tab 收起",
            };
            const float btnH = 36f;
            float footerH = Pad + btnH + 10f + tips.Length * (LineH + LineGap);
            // 底部区以左下角为原点向上排：按钮在最底，提示行依次向上
            float tipBase = Pad + btnH + 10f;
            for (int i = 0; i < tips.Length; i++)
            {
                UGuiFactory.CreateText(sidePanel, "Tip_" + i, tips[i], BodySize,
                    new Color(0.70f, 0.82f, 0.92f, 1f), TextAnchor.UpperLeft,
                    BottomLeft, BottomLeft, new Vector2(316f, LineH),
                    new Vector2(Pad, tipBase + (tips.Length - 1 - i) * (LineH + LineGap)));
            }
            UGuiFactory.CreateButton(sidePanel, "BackToMenuBtn", "返回主菜单", BodySize,
                new Vector2(140f, btnH), new Vector2(Pad, Pad),
                OnReturnToMenu, BottomLeft);
            UGuiFactory.CreateButton(sidePanel, "QuitBtn", "退出游戏", BodySize,
                new Vector2(140f, btnH), new Vector2(Pad + 152f, Pad),
                OnQuitGame, BottomLeft);
        }

        private static Text AddLine(RectTransform parent, string name, string text, float y,
            int fontSize, Color color)
        {
            return UGuiFactory.CreateText(parent, name, text, fontSize, color,
                TextAnchor.UpperLeft, TopLeft, TopLeft,
                new Vector2(292f, LineH), new Vector2(Pad, y));
        }

        private void Refresh()
        {
            bool connected = netClient != null && netClient.IsConnected;
            string roomLabel = string.IsNullOrEmpty(roomManager.CurrentRoomId) ? "无" : roomManager.CurrentRoomId;

            statusText.text = $"服务器：{netClient?.Host}:{netClient?.Port}  RTT：{netClient?.LastRttMs ?? 0}ms  状态：{(connected ? "已连接" : "未连接")}  ID：{playerId}";
            BattleCombatController combat = GetComponent<BattleCombatController>();
            PlayerEntity self = entityManager != null ? entityManager.LocalEntity : null;
            int hp = combat != null ? combat.LocalHp : (self != null ? self.Hp : 0);
            int maxHp = combat != null ? combat.LocalMaxHp : (self != null ? self.MaxHp : 100);
            int score = combat != null ? combat.LocalScore : (self != null ? self.Score : 0);
            combatText.text = $"击杀 {score} · 分数 {score}    HP：{hp}/{maxHp}";
            flowText.text = $"流程：{(flowActive ? "主菜单已启动" : "未启动")}";
            connectBtn.GetComponentInChildren<Text>().text = connected ? "断开连接" : "连接服务器";

            string hostName = roomManager.GetPlayerName(roomManager.HostPlayerId);
            if (string.IsNullOrEmpty(hostName))
                hostName = roomManager.HostPlayerId > 0 ? $"玩家{roomManager.HostPlayerId}" : "无";
            roomText.text = $"房间号：{roomLabel}    房主：{hostName}";

            sb.Length = 0;
            var players = roomManager.Players;
            for (int i = 0; i < players.Count; i++)
            {
                RoomPlayer p = players[i];
                string me = p.PlayerId == playerId ? "（我）" : string.Empty;
                string host = p.PlayerId == roomManager.HostPlayerId ? " [房主]" : string.Empty;
                sb.AppendLine($"{i + 1}. {p.PlayerName}{me}{host}");
            }
            if (sb.Length == 0) sb.Append("（未加入房间）");
            playersText.text = sb.ToString();

            if (entityManager != null)
            {
                PlayerEntity local = entityManager.LocalEntity;
                string pos = local == null ? "本地玩家：未生成"
                    : $"本地坐标：({local.transform.position.x:F2}, {local.transform.position.y:F2})";
                runtimeText.text = $"场上实体：{entityManager.ActiveCount}   {pos}";
            }
            hintText.text = $"FPS：{smoothedFps:F0}    提示：{status}";

            // 宽度按最长行 preferredWidth + 左右各 12 实测；高度不超过屏幕 80%
            float maxW = 0f;
            Text[] lines = { statusText, combatText, flowText, roomText, playersText, runtimeText, hintText };
            Canvas.ForceUpdateCanvases();
            for (int i = 0; i < lines.Length; i++)
                if (lines[i] != null) maxW = Mathf.Max(maxW, lines[i].preferredWidth);

            const float btnH = 36f;
            const int tipCount = 4;
            float footerH = Pad + btnH + 10f + tipCount * (LineH + LineGap);
            float contentNeedH = content.sizeDelta.y;
            // CanvasScaler 采用 1920x1080 参考分辨率：按参考坐标系算 80% 上限，
            // 使 1920x1080 / 1280x720 等任意 Game 视图尺寸下比例一致、文字不被裁
            const float canvasH = 1080f;
            const float canvasW = 1920f;
            float availableH = canvasH * 0.80f;
            float viewportH = Mathf.Max(60f, Mathf.Min(contentNeedH, availableH - Pad - TitleH - footerH));
            float panelW = Mathf.Clamp(Mathf.Max(320f, maxW + Pad * 2f), 320f, Mathf.Min(620f, canvasW * 0.40f));
            float panelH = Mathf.Min(Pad + TitleH + viewportH + footerH, availableH);

            sidePanel.sizeDelta = new Vector2(panelW, panelH);
            // 所有文本行宽度同步到面板可用宽度，保证最长行也不被裁
            float innerW = panelW - Pad * 2f;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i] != null)
                {
                    var rt = lines[i].rectTransform;
                    rt.sizeDelta = new Vector2(innerW, rt.sizeDelta.y);
                }
            }
            content.sizeDelta = new Vector2(innerW, contentNeedH);
            contentViewport.sizeDelta = new Vector2(panelW - Pad * 2f, viewportH);
            contentViewport.anchoredPosition = new Vector2(Pad, -(Pad + TitleH));
        }

        #endregion
    }
}
