// ============================================================================
// BattleMoveController.cs —— 服务端权威移动客户端总控（门面）
//
// 串联三个职责，业务逻辑类只需与之打交道：
//   * PlayerInput        ：采集 WASD，通过现有 NetClient.Send 发送 MoveInputReq；
//   * PlayerEntityManager：按服务端广播创建/回收/插值玩家实体；
//   * NetClient          ：直接复用场景里已有的连接，不新建 socket、不改 TCP 底层。
//
// 接收链路：
//   NetClient.OnPacket（主线程） -> 筛选 PlayerPositionBroadcast -> EntityManager.ApplySnapshot
// 身份链路：
//   NetClient.OnLoginRsp.player_id -> EntityManager.SetLocalPlayerId（区分本地/其他玩家）
// ============================================================================

using Game.Net;
using Game.Protocol;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>战斗移动总控：挂载到战斗场景 GameObject，并在 Inspector 拖好输入/实体管理引用</summary>
    public class BattleMoveController : MonoBehaviour
    {
        #region Inspector 引用

        [Header("依赖（复用现有对象，不新建连接）")]
        [SerializeField] private NetClient netClient;             // 场景已有的 NetClient
        [SerializeField] private PlayerInput playerInput;         // 输入采集组件
        [SerializeField] private PlayerEntityManager entityManager; // 实体管理组件

        #endregion

        #region 生命周期

        private void Awake()
        {
            // 允许只拖部分引用，其余自动查找同物体组件，降低接线成本
            if (netClient == null) netClient = GetComponent<NetClient>();
            if (playerInput == null) playerInput = GetComponent<PlayerInput>();
            if (entityManager == null) entityManager = GetComponent<PlayerEntityManager>();
        }

        private void Start()
        {
            if (netClient == null)
            {
                Debug.LogError("[BattleMoveController] 未找到 NetClient，移动同步不可用");
                return;
            }

            // 订阅 NetClient 的现有回调，全部在 Unity 主线程触发
            netClient.OnPacket += HandlePacket;
            netClient.OnLoginRsp += HandleLoginRsp;
            netClient.OnDisconnected += HandleDisconnected;

            // 若登录已完成（OnLoginRsp 可能早于本组件订阅），仍可主动补充绑定
            if (playerInput != null) playerInput.Bind(netClient);
        }

        private void Update()
        {
            // 每帧驱动所有实体做插值，保证移动表现平滑
            if (entityManager != null) entityManager.Tick();
        }

        private void OnDestroy()
        {
            if (netClient != null)
            {
                netClient.OnPacket -= HandlePacket;
                netClient.OnLoginRsp -= HandleLoginRsp;
                netClient.OnDisconnected -= HandleDisconnected;
            }
            if (playerInput != null) playerInput.Stop();
        }

        #endregion

        #region 对外接口

        /// <summary>手动设置本地玩家 ID（若登录流程不经过 OnLoginRsp 可调用）</summary>
        public void SetLocalPlayerId(long playerId)
        {
            if (entityManager != null) entityManager.SetLocalPlayerId(playerId);
        }

        #endregion

        #region NetClient 回调分发

        /// <summary>收到任意服务器封包：只处理位置广播，其它消息交给对应业务模块</summary>
        private void HandlePacket(Packet packet)
        {
            if (packet == null || packet.BodyCase != Packet.BodyOneofCase.PlayerPositionBroadcast) return;

            if (entityManager != null)
            {
                entityManager.ApplySnapshot(packet.PlayerPositionBroadcast);
            }
        }

        /// <summary>登录返回后拿到本地 player_id，用于区分本地玩家与其他玩家</summary>
        private void HandleLoginRsp(LoginRsp rsp)
        {
            if (rsp != null && rsp.Code == 0)
            {
                SetLocalPlayerId(rsp.PlayerId);
            }
        }

        /// <summary>断线时停止输入上报并清理实体，避免残留旧玩家</summary>
        private void HandleDisconnected()
        {
            if (playerInput != null) playerInput.Stop();
            if (entityManager != null) entityManager.Clear();
        }

        #endregion
    }
}
