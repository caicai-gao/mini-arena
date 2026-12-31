package com.game.server;

/**
 * AI 训练机（服务端权威）：房间创建后自动补 1 个，供单人练习战斗。
 *
 * 它与真人玩家共用 ArenaWorld 的权威坐标 / 碰撞 / 战斗状态管线，
 * 只是没有 TCP Session，移动与攻击由服务端 AI 在 20Hz tick 中驱动。
 */
public class Bot {
    public static final long BOT_ID_START = 90001L; // bot playerId 起点（客户端 >=90000 视为 bot）
    public static final String NAME = "训练机";
    public static final float MOVE_SPEED = 4.0f;     // 比玩家 6.0 慢，便于练习
    public static final float ATTACK_RANGE = 1.8f;   // 进入该距离才攻击
    public static final long ATTACK_INTERVAL_MS = 1300L;  // 攻击间隔至少 1.3 秒（放慢节奏）
    public static final long WINDUP_MS = 350L;            // 出招前 0.35 秒前摇（先播挥砍前摇再结算伤害）
    public static final int ATTACK_DAMAGE = 10;
    public static final long RESPAWN_DELAY_MS = 3000L;
    /** 打完一轮后撤去捡金币的时长（hit-and-run）：避免多个训练机一直贴身把玩家按住打 */
    public static final long RETREAT_MS = 2500L;

    public final long playerId;
    public final String roomId;
    public long lastAttackMs = -ATTACK_INTERVAL_MS; // 保证首次可立即攻击
    public long windupStartMs = -1L;                // 前摇开始时刻，-1 表示未在前摇
    public long windupTargetId = -1L;               // 前摇锁定的目标 playerId
    public long retreatUntilMs = 0L;                // 后撤/捡金币阶段的截止时刻

    public Bot(long playerId, String roomId) {
        this.playerId = playerId;
        this.roomId = roomId;
    }
}
