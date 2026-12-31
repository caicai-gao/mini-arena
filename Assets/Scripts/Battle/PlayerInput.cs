// ============================================================================
// PlayerInput.cs —— 客户端输入采集与发送（服务端权威移动）
//
// 核心规则：
//   客户端只采集 WASD 方向，打包成 MoveInputReq 发给服务端，
//   绝不修改本地玩家的 transform.position，也不推算速度/碰撞/最终坐标。
//   所有位置以后续服务端广播的 PlayerPositionBroadcast 为准。
//
// 发送策略：
//   * 方向变化时立即上报（保证响应及时）；
//   * 方向不变时按固定间隔重发（防止服务端丢包后玩家一直“卡住移动”）；
//   * 松手归零 / 失焦 / 断线时发送一次 (0,0) 停止输入。
// ============================================================================

using Game.Net;
using Game.Protocol;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>采集 WASD 输入并通过现有 NetClient 发送方向消息</summary>
    public class PlayerInput : MonoBehaviour
    {
        #region Inspector 配置

        [Header("输入上报间隔（秒）")]
        [Tooltip("方向不变时的重发周期，一般取 0.05s（20Hz），与服务端 tick 匹配")]
        [SerializeField] private float repeatSendInterval = 0.05f;

        #endregion

        private NetClient netClient;
        private int lastMoveX;
        private int lastMoveY;
        private float sendTimer;
        private bool enabledInput;
        private bool paused; // 结算卡片显示期间屏蔽移动输入，不暂停服务端

        /// <summary>
        /// 朝向的唯一定义：最近一次有效移动输入方向（弧度）。
        /// 只在 (moveX,moveY) 非 0 时更新，无输入时保持不变；
        /// 发送 AttackReq 与绘制朝向指示器都直接取它，绝不在攻击时临时另算。
        /// </summary>
        public float ClientLocalFacing { get; private set; }

        /// <summary>绑定现有的 NetClient（不新建连接）；传 null 可暂停输入上报</summary>
        public void Bind(NetClient client)
        {
            netClient = client;
            enabledInput = client != null;
            if (!enabledInput) lastMoveX = lastMoveY = 0;
        }

        /// <summary>设置输入屏蔽（结算期间暂停上报移动；恢复时立即上报一次停止，避免残留方向）</summary>
        public void SetPaused(bool value)
        {
            if (paused == value) return;
            paused = value;
            if (paused) Stop();
            else { lastMoveX = 0; lastMoveY = 0; sendTimer = 0f; }
        }

        private void Update()
        {
            if (!enabledInput || paused || netClient == null || !netClient.IsConnected) return;

            // 采集 WASD：归一化为 -1 / 0 / 1，斜向组合也保持各分量在 [-1,1]
            int moveX = (Input.GetKey(KeyCode.D) ? 1 : 0) - (Input.GetKey(KeyCode.A) ? 1 : 0);
            int moveY = (Input.GetKey(KeyCode.W) ? 1 : 0) - (Input.GetKey(KeyCode.S) ? 1 : 0);

            // 仅当存在有效方向输入时更新 ClientLocalFacing，松手时保持不变
            if (moveX != 0 || moveY != 0)
            {
                ClientLocalFacing = Mathf.Atan2(moveY, moveX);
            }

            sendTimer += Time.deltaTime;
            bool changed = moveX != lastMoveX || moveY != lastMoveY;

            // 方向变化立即发送；否则按固定间隔重发，避免丢包导致持续移动
            if (changed || sendTimer >= repeatSendInterval)
            {
                SendInput(moveX, moveY);
                lastMoveX = moveX;
                lastMoveY = moveY;
                sendTimer = 0f;
            }
        }

        /// <summary>发送一份方向输入（复用 NetClient.Send，不碰 TCP 底层）</summary>
        private void SendInput(int moveX, int moveY)
        {
            var packet = new Packet
            {
                MoveInputReq = new MoveInputReq
                {
                    MoveX = moveX,
                    MoveY = moveY
                }
            };
            netClient.Send(packet);
        }

        /// <summary>立即上报一次停止移动，用于断线、失焦或暂停输入</summary>
        public void Stop()
        {
            if (netClient != null && netClient.IsConnected)
            {
                SendInput(0, 0);
            }
            lastMoveX = 0;
            lastMoveY = 0;
            sendTimer = 0f;
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            // 切出窗口时停止移动，避免回到游戏后服务端认为玩家仍在按键
            if (!hasFocus) Stop();
        }

        private void OnDisable()
        {
            Stop();
        }
    }
}
