// ============================================================================
// RoomManager.cs —— 房间业务层（服务端权威）
//
// 职责：
//   1. 订阅现有 NetClient.OnPacket，把房间相关的服务器封包分发为强类型 C# 事件；
//   2. 对外提供“创建房间 / 加入房间”方法，内部复用 NetClient.Send 发包，
//      不新建任何 socket 连接，也不触碰 TCP 分包与心跳逻辑；
//   3. 缓存服务端下发的房间号与玩家列表，客户端不自行推算房间状态。
//
// 为什么单独拆一层：
//   网络层（NetClient）只负责收发字节，房间业务与 UI 解耦，
//   便于后续扩展 RoomUI、Battle 等模块，也是这类联机结构常见的分层写法。
// ============================================================================

using System;
using System.Collections.Generic;
using Game.Net;
using Game.Protocol;
using UnityEngine;

namespace Game.Room
{
    /// <summary>
    /// 房间管理器：挂载到场景中常驻 GameObject，绑定 NetClient 后即可使用。
    /// 所有房间状态均由服务端广播驱动，客户端只做展示与请求。
    /// </summary>
    public class RoomManager : MonoBehaviour
    {
        #region 对外事件（在 Unity 主线程触发，订阅者可直接访问 Unity API）

        /// <summary>收到创建房间返回（含结果码与服务端分配的房间号）</summary>
        public event Action<CreateRoomRsp> OnCreateRoomRsp;

        /// <summary>收到房间玩家列表广播：房间号或成员发生变化时触发</summary>
        public event Action<RoomPlayerListBroadcast> OnRoomPlayerList;

        /// <summary>昵称映射更新时触发（静态事件，供玩家实体刷新头顶昵称）</summary>
        public static event Action OnPlayerNamesUpdated;

        #endregion

        #region 服务端权威状态（只读对外暴露）

        /// <summary>当前所处房间号，未加入时为 null；仅由服务端广播更新</summary>
        public string CurrentRoomId { get; private set; }

        /// <summary>房主玩家 ID</summary>
        public long HostPlayerId { get; private set; }

        /// <summary>当前房间玩家列表快照（只读，防止外部修改）</summary>
        public IReadOnlyList<RoomPlayer> Players => players;

        private readonly List<RoomPlayer> players = new List<RoomPlayer>();

        // playerId -> playerName 映射，供玩家实体头顶昵称、调试面板等按 ID 查名字
        private readonly Dictionary<long, string> playerNames = new Dictionary<long, string>();

        #endregion

        #region 昵称查询

        /// <summary>
        /// 按 playerId 查询玩家昵称；广播中尚未包含该玩家时返回 null。
        /// 数据来源为服务端 RoomPlayerListBroadcast，客户端不自行编造昵称。
        /// </summary>
        public string GetPlayerName(long playerId)
        {
            return playerNames.TryGetValue(playerId, out string name) ? name : null;
        }

        #endregion

        #region 私有字段

        private NetClient netClient; // 复用的现有网络连接，不新建
        private bool subscribed;    // 防止重复订阅 OnPacket

        #endregion

        #region 生命周期

        private void OnDestroy()
        {
            Unbind();
        }

        #endregion

        #region 绑定现有 NetClient

        /// <summary>
        /// 绑定已有的 NetClient 实例（例如与 NetTest 共用同一个 NetClient 组件）。
        /// 重复调用会先解绑旧的，避免事件重复订阅导致回调执行多次。
        /// </summary>
        public void Bind(NetClient client)
        {
            if (client == null)
            {
                Debug.LogError("[RoomManager] Bind 失败：NetClient 为空");
                return;
            }

            Unbind();
            netClient = client;
            netClient.OnPacket += HandlePacket;
            subscribed = true;
        }

        /// <summary>解除与 NetClient 的订阅，通常在销毁或切换连接时调用</summary>
        public void Unbind()
        {
            if (subscribed && netClient != null)
            {
                netClient.OnPacket -= HandlePacket;
            }
            subscribed = false;
            netClient = null;
        }

        #endregion

        #region 发送请求（复用 NetClient.Send）

        /// <summary>
        /// 请求创建房间：房间号由服务端权威生成，客户端只传一个可选的房间展示名。
        /// </summary>
        public void SendCreateRoom(string roomName = "")
        {
            if (!CanSend("创建房间")) return;

            var packet = new Packet
            {
                CreateRoomReq = new CreateRoomReq { RoomName = roomName ?? string.Empty }
            };
            netClient.Send(packet);
            Debug.Log("[RoomManager] 已发送创建房间请求");
        }

        /// <summary>
        /// 请求加入房间：把用户输入的房间号交给服务端校验（是否存在、是否已满等）。
        /// </summary>
        public void SendJoinRoom(string roomId)
        {
            if (!CanSend("加入房间")) return;

            roomId = roomId?.Trim() ?? string.Empty;
            if (roomId.Length == 0)
            {
                Debug.LogWarning("[RoomManager] 房间号为空，取消加入");
                return;
            }

            var packet = new Packet
            {
                JoinRoomReq = new JoinRoomReq { RoomId = roomId }
            };
            netClient.Send(packet);
            Debug.Log($"[RoomManager] 已发送加入房间请求，roomId={roomId}");
        }

        /// <summary>发送前的统一校验：是否已绑定且连接可用</summary>
        private bool CanSend(string actionName)
        {
            if (netClient == null)
            {
                Debug.LogError($"[RoomManager] 未绑定 NetClient，无法{actionName}");
                return false;
            }
            if (!netClient.IsConnected)
            {
                Debug.LogWarning($"[RoomManager] 尚未连接服务器，无法{actionName}");
                return false;
            }
            return true;
        }

        #endregion

        #region 接收服务器封包并分发

        /// <summary>
        /// 由 NetClient.OnPacket 在主线程调用，按 oneof 类型分发房间消息。
        /// 注意：NetClient 已保证该回调在主线程执行，因此可直接刷新 Unity UI。
        /// </summary>
        private void HandlePacket(Packet packet)
        {
            if (packet == null) return;

            switch (packet.BodyCase)
            {
                case Packet.BodyOneofCase.CreateRoomRsp:
                    HandleCreateRoomRsp(packet.CreateRoomRsp);
                    break;

                case Packet.BodyOneofCase.RoomPlayerListBroadcast:
                    HandleRoomPlayerList(packet.RoomPlayerListBroadcast);
                    break;

                // 其余消息（心跳、登录等）由 NetClient 或其它业务模块处理，这里忽略
                default:
                    break;
            }
        }

        /// <summary>处理创建房间返回：仅记录服务端分配的房间号，并通知上层</summary>
        private void HandleCreateRoomRsp(CreateRoomRsp rsp)
        {
            if (rsp.Code == 0)
            {
                Debug.Log($"[RoomManager] 创建房间成功，roomId={rsp.RoomId}");
            }
            else
            {
                Debug.LogWarning($"[RoomManager] 创建房间失败，code={rsp.Code}, msg={rsp.Message}");
            }

            OnCreateRoomRsp?.Invoke(rsp);
        }

        /// <summary>
        /// 处理房间玩家列表广播：用服务端下发的全量快照覆盖本地缓存，
        /// 再通知 UI 刷新，确保客户端与服务端权威状态一致。
        /// </summary>
        private void HandleRoomPlayerList(RoomPlayerListBroadcast broadcast)
        {
            CurrentRoomId = broadcast.RoomId;
            HostPlayerId = broadcast.HostPlayerId;

            players.Clear();
            playerNames.Clear();
            for (int i = 0; i < broadcast.Players.Count; i++)
            {
                RoomPlayer p = broadcast.Players[i];
                players.Add(p);
                playerNames[p.PlayerId] = p.PlayerName;
            }

            Debug.Log($"[RoomManager] 房间 {CurrentRoomId} 玩家列表更新，人数={players.Count}");
            OnRoomPlayerList?.Invoke(broadcast);
            OnPlayerNamesUpdated?.Invoke();
        }

        #endregion
    }
}
