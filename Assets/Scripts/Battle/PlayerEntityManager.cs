// ============================================================================
// PlayerEntityManager.cs —— 玩家实体预制体管理（对象池 + 全量快照同步）
//
// 职责：
//   1. 根据服务端广播的 PlayerPositionBroadcast（全量快照）创建 / 更新 / 回收玩家实体；
//   2. 用对象池复用预制体，避免频繁 Instantiate/Destroy 带来的 GC 抖动；
//   3. 区分本地玩家与其他玩家：本地玩家用更小的插值延迟（手感更跟手），
//      并可通过 OnLocalPlayerCreated 事件通知相机跟随等模块；
//   4. 每帧驱动所有实体执行插值。
//
// 注意：所有坐标权威来自服务端，本类只做“快照 -> 表现”的映射，不推算位置。
// ============================================================================

using System.Collections.Generic;
using Game.Protocol;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>玩家实体管理器：可挂载到战斗场景的管理 GameObject 上</summary>
    public class PlayerEntityManager : MonoBehaviour
    {
        #region Inspector 配置

        [Header("预制体")]
        [SerializeField] private GameObject playerPrefab; // 玩家预制体，需挂 PlayerEntity 脚本
        [SerializeField] private Transform entityRoot;    // 实体挂载父节点，留空则用本物体

        [Header("插值参数（秒）")]
        [Tooltip("本地玩家插值延迟，越小越跟手，但最终位置仍由服务端决定")]
        [SerializeField] private float localInterpolationDelay = 0.03f;
        [Tooltip("其他玩家插值延迟，取约 2 个服务端 tick，用于吸收网络抖动")]
        [SerializeField] private float remoteInterpolationDelay = 0.1f;
        [Tooltip("位置差超过该距离直接吸附，避免传送/重连时拉丝")]
        [SerializeField] private float teleportThreshold = 3f;
        [SerializeField] private int maxSnapshotsPerEntity = 16;

        [Header("调试")]
        [Tooltip("开启后打印每次快照的 PosX/PosY 与实体坐标，用于排查同步问题；默认关闭避免刷屏")]
        [SerializeField] private bool debugLog = false;

        #endregion

        #region 对外事件与查询

        /// <summary>本地玩家实体创建/确认时触发，便于相机跟随、UI 高亮等</summary>
        public event System.Action<PlayerEntity> OnLocalPlayerChanged;

        /// <summary>当前本地玩家实体（可能为 null）</summary>
        public PlayerEntity LocalEntity { get; private set; }

        /// <summary>按 playerId 查询实体</summary>
        public bool TryGetEntity(long playerId, out PlayerEntity entity)
        {
            return activeEntities.TryGetValue(playerId, out entity);
        }

        /// <summary>当前活跃实体数量</summary>
        public int ActiveCount => activeEntities.Count;

        #endregion

        #region 内部数据

        private readonly Dictionary<long, PlayerEntity> activeEntities = new Dictionary<long, PlayerEntity>();
        private readonly Queue<GameObject> pool = new Queue<GameObject>();
        private readonly HashSet<long> seenIds = new HashSet<long>();

        private long localPlayerId;
        private bool hasLocalPlayerId;

        #endregion

        /// <summary>设置本地玩家 ID（通常来自 LoginRsp.player_id），用于区分本地/其他玩家</summary>
        public void SetLocalPlayerId(long playerId)
        {
            localPlayerId = playerId;
            hasLocalPlayerId = true;

            // 若实体已存在，重新代入本地身份并刷新引用
            if (activeEntities.TryGetValue(playerId, out PlayerEntity entity))
            {
                entity.Initialize(playerId, true, localInterpolationDelay,
                                  teleportThreshold, maxSnapshotsPerEntity);
                LocalEntity = entity;
                OnLocalPlayerChanged?.Invoke(entity);
            }
        }

        /// <summary>
        /// 应用一次服务端位置广播（全量快照）。
        /// 未在广播中出现的实体会被回收，保证表现与服务端权威状态一致。
        /// </summary>
        public void ApplySnapshot(PlayerPositionBroadcast broadcast)
        {
            // 第 18 轮：结算卡片显示期间冻结战场——不再推入新快照，
            // 服务端 bot 即使继续移动/攻击，画面也保持定格。
            if (BattleFreeze.Frozen) return;

            if (broadcast == null || playerPrefab == null)
            {
                Debug.LogWarning("[PlayerEntityManager] 缺少广播数据或 playerPrefab，忽略本次快照");
                return;
            }

            seenIds.Clear();
            var states = broadcast.States;

            for (int i = 0; i < states.Count; i++)
            {
                PlayerState state = states[i];
                long id = state.PlayerId;
                seenIds.Add(id);

                bool isLocal = hasLocalPlayerId && id == localPlayerId;

                if (!activeEntities.TryGetValue(id, out PlayerEntity entity))
                {
                    entity = Spawn(id, isLocal);
                }

                // 把服务端坐标映射为 Unity 世界坐标：2D 俯视角使用 XY 平面
                Vector3 worldPos = new Vector3(state.PosX, state.PosY, 0f);
                entity.PushSnapshot(worldPos, state.Facing);
                // 同步服务端权威战斗状态（HP / 存活 / 分数 / buff 位掩码）
                entity.ApplyCombatState(state.Hp, state.MaxHp, state.Alive, state.Score);
                entity.ApplyBuffFlags(state.BuffFlags);

                // 诊断日志：由 debugLog 开关控制，便于排查「服务端坐标 -> 实体表现」链路
                if (debugLog)
                {
                    Debug.Log($"[Y诊断] id={id} PosX={state.PosX:F3} PosY={state.PosY:F3} worldPos={worldPos} transform={entity.transform.position}");
                }
            }

            // 回收本次广播中已不存在的实体（例如玩家离开房间）
            RecycleMissingEntities();
        }

        /// <summary>每帧驱动全部实体插值</summary>
        public void Tick()
        {
            // 冻结期间停止插值推进：人物、朝向、训练机全部定格在结算那一刻的姿态
            if (BattleFreeze.Frozen) return;

            foreach (var pair in activeEntities)
            {
                pair.Value.Tick();
            }
        }

        /// <summary>断线或退出战斗时清空所有实体并归还对象池</summary>
        public void Clear()
        {
            foreach (var pair in activeEntities)
            {
                Recycle(pair.Value);
            }
            activeEntities.Clear();
            LocalEntity = null;
        }

        #region 对象池与实体生命周期

        private PlayerEntity Spawn(long playerId, bool isLocal)
        {
            GameObject go = pool.Count > 0 ? pool.Dequeue() : Instantiate(playerPrefab);

            Transform parent = entityRoot != null ? entityRoot : transform;
            go.transform.SetParent(parent, false);
            go.transform.position = new Vector3(0f, 0f, 0f);
            go.transform.rotation = Quaternion.identity;
            go.name = $"Player_{playerId}";
            go.SetActive(true);

            PlayerEntity entity = go.GetComponent<PlayerEntity>();
            if (entity == null)
            {
                // 约定预制体应挂 PlayerEntity；若遗漏则补加并给出提示，方便调试
                Debug.LogWarning($"[PlayerEntityManager] 预制体 {playerPrefab.name} 未挂 PlayerEntity，已自动添加");
                entity = go.AddComponent<PlayerEntity>();
            }

            float delay = isLocal ? localInterpolationDelay : remoteInterpolationDelay;
            entity.Initialize(playerId, isLocal, delay, teleportThreshold, maxSnapshotsPerEntity);

            activeEntities[playerId] = entity;

            if (isLocal)
            {
                LocalEntity = entity;
                OnLocalPlayerChanged?.Invoke(entity);
            }

            return entity;
        }

        private void Recycle(PlayerEntity entity)
        {
            entity.Reset();
            GameObject go = entity.gameObject;
            go.SetActive(false);
            pool.Enqueue(go);
        }

        private void RecycleMissingEntities()
        {
            // 先收集待删除的 key，避免遍历字典时修改集合
            List<long> toRemove = null;
            foreach (var key in activeEntities.Keys)
            {
                if (!seenIds.Contains(key))
                {
                    if (toRemove == null) toRemove = new List<long>();
                    toRemove.Add(key);
                }
            }

            if (toRemove == null) return;

            for (int i = 0; i < toRemove.Count; i++)
            {
                long id = toRemove[i];
                PlayerEntity entity = activeEntities[id];
                if (ReferenceEquals(entity, LocalEntity)) LocalEntity = null;
                Recycle(entity);
                activeEntities.Remove(id);
            }
        }

        #endregion
    }
}
