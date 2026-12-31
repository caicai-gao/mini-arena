// ============================================================================
// BattleFreeze.cs —— 结算冻结开关（第 18 轮）
//
// 背景：结算卡片弹出时，服务端 bot 仍在移动/攻击，客户端照旧处理广播与伤害事件，
//       导致"结算了但游戏画面还在打"。
//
// 方案：以 BattleCombatController.ResultShown 为唯一开关，向本静态类同步冻结状态；
//       表现层（实体快照推入、插值推进、战斗事件播放）全部读这一个布尔值。
//       服务端不停手（协议没有 leave 消息），但玩家看到的是定格 + 遮罩。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>战场表现层冻结开关：结算卡片展示期间为 true</summary>
    public static class BattleFreeze
    {
        /// <summary>当前是否处于冻结状态（只读）</summary>
        public static bool Frozen { get; private set; }

        /// <summary>设置冻结状态，变化时打印一行日志便于验收</summary>
        public static void Set(bool frozen)
        {
            if (Frozen == frozen) return;
            Frozen = frozen;
            Debug.Log($"[冻结] 战场表现层 {(frozen ? "已冻结（位置/特效/音效全部静止）" : "已恢复")}");
        }
    }
}
