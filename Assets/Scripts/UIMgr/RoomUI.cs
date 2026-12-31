// ============================================================================
// RoomUI.cs —— 房间界面逻辑（UGUI）
//
// 功能：
//   * 「创建房间」按钮：调用 RoomManager.SendCreateRoom 向服务端发起请求；
//   * 输入房间号 + 「加入房间」按钮：调用 RoomManager.SendJoinRoom；
//   * 显示当前房间号与玩家列表，数据源全部来自服务端广播（服务端权威）。
//
// 说明：
//   * 本脚本只负责 UI 交互与展示，不直接碰 NetClient 的收发细节，
//     请求发送与消息分发都委托给 RoomManager，保证分层清晰。
//   * 控件可在 Inspector 中拖拽绑定；若未绑定，会在 Awake 尝试自动查找同物体组件。
// ============================================================================

using System.Collections.Generic;
using System.Text;
using Game.Net;
using Game.Protocol;
using Game.Room;
using UnityEngine;
using UnityEngine.UI;

namespace Game.UIMgr
{
    /// <summary>房间面板：创建房间、输入房间号加入、展示房间号与玩家列表</summary>
    public class RoomUI : MonoBehaviour
    {
        #region Inspector 控件引用

        [Header("依赖")]
        [SerializeField] private NetClient netClient;       // 复用场景中已有的 NetClient
        [SerializeField] private RoomManager roomManager;   // 房间业务层

        [Header("操作控件")]
        [SerializeField] private Button createRoomButton;   // 创建房间按钮
        [SerializeField] private InputField roomIdInput;    // 房间号输入框
        [SerializeField] private Button joinRoomButton;     // 加入房间按钮

        [Header("展示控件")]
        [SerializeField] private Text roomIdText;           // 当前房间号
        [SerializeField] private Text playerListText;       // 玩家列表
        [SerializeField] private Text statusText;           // 提示信息（创建/加入结果等，可选）

        #endregion

        #region 生命周期

        private void Awake()
        {
            // 允许只在 Inspector 拖一部分，其余自动查找同物体组件，降低接线成本
            if (netClient == null) netClient = GetComponent<NetClient>();
            if (roomManager == null) roomManager = GetComponent<RoomManager>();
        }

        private void Start()
        {
            // 把现有 NetClient 绑定到 RoomManager（不新建连接）
            if (roomManager != null && netClient != null)
            {
                roomManager.Bind(netClient);
            }
            else
            {
                Debug.LogError("[RoomUI] 缺少 NetClient 或 RoomManager 引用，房间功能不可用");
            }

            // 绑定按钮点击事件
            if (createRoomButton != null) createRoomButton.onClick.AddListener(OnCreateRoomClicked);
            if (joinRoomButton != null) joinRoomButton.onClick.AddListener(OnJoinRoomClicked);

            // 订阅房间业务层的回调（回调已由 NetClient 切回 Unity 主线程）
            if (roomManager != null)
            {
                roomManager.OnCreateRoomRsp += HandleCreateRoomRsp;
                roomManager.OnRoomPlayerList += HandleRoomPlayerList;
            }

            SetStatus("请输入房间号加入，或点击创建房间");
        }

        private void OnDestroy()
        {
            // 解绑事件与监听，避免对象销毁后回调仍持有引用
            if (createRoomButton != null) createRoomButton.onClick.RemoveListener(OnCreateRoomClicked);
            if (joinRoomButton != null) joinRoomButton.onClick.RemoveListener(OnJoinRoomClicked);

            if (roomManager != null)
            {
                roomManager.OnCreateRoomRsp -= HandleCreateRoomRsp;
                roomManager.OnRoomPlayerList -= HandleRoomPlayerList;
            }
        }

        #endregion

        #region 按钮点击

        /// <summary>点击「创建房间」：房间号由服务端分配，返回后通过回调展示</summary>
        private void OnCreateRoomClicked()
        {
            if (roomManager == null) return;
            SetStatus("正在创建房间...");
            roomManager.SendCreateRoom();
        }

        /// <summary>点击「加入房间」：把输入框中的房间号交给服务端校验</summary>
        private void OnJoinRoomClicked()
        {
            if (roomManager == null || roomIdInput == null) return;

            string roomId = roomIdInput.text.Trim();
            if (roomId.Length == 0)
            {
                SetStatus("请先输入房间号");
                return;
            }

            SetStatus($"正在加入房间 {roomId}...");
            roomManager.SendJoinRoom(roomId);
        }

        #endregion

        #region 房间消息回调

        /// <summary>创建房间返回：成功时展示服务端分配的房间号，失败时展示错误原因</summary>
        private void HandleCreateRoomRsp(CreateRoomRsp rsp)
        {
            if (rsp.Code == 0)
            {
                SetRoomIdText(rsp.RoomId);
                SetStatus($"创建成功，房间号：{rsp.RoomId}");
            }
            else
            {
                SetStatus($"创建失败：{rsp.Message}（code={rsp.Code}）");
            }
        }

        /// <summary>
        /// 房间玩家列表广播：服务端权威推送，直接刷新房间号与玩家列表。
        /// 加入房间成功后也会收到该广播，因此这里就是加入结果的最终刷新点。
        /// </summary>
        private void HandleRoomPlayerList(RoomPlayerListBroadcast broadcast)
        {
            SetRoomIdText(broadcast.RoomId);
            RefreshPlayerList(broadcast.Players, broadcast.HostPlayerId);
            SetStatus($"房间 {broadcast.RoomId} 当前 {broadcast.Players.Count} 名玩家");
        }

        #endregion

        #region UI 刷新辅助

        private void SetRoomIdText(string roomId)
        {
            if (roomIdText != null)
            {
                roomIdText.text = $"房间号：{roomId}";
            }
        }

        private void SetStatus(string message)
        {
            if (statusText != null)
            {
                statusText.text = message;
            }
        }

        /// <summary>按服务端玩家列表拼接展示文本，并标记房主</summary>
        private void RefreshPlayerList(IReadOnlyList<RoomPlayer> players, long hostPlayerId)
        {
            if (playerListText == null) return;

            var sb = new StringBuilder();
            sb.AppendLine("玩家列表：");
            for (int i = 0; i < players.Count; i++)
            {
                RoomPlayer p = players[i];
                string hostTag = p.PlayerId == hostPlayerId ? " [房主]" : string.Empty;
                string readyTag = p.IsReady ? " (已准备)" : string.Empty;
                sb.AppendLine($"{i + 1}. {p.PlayerName}{hostTag}{readyTag}");
            }
            playerListText.text = sb.ToString();
        }

        #endregion
    }
}
