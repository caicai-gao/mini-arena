package com.game.server;

/**
 * 单个 buff 实例（服务端权威）。
 * 每个玩家 / 训练机各持有自己的 buff 列表，由 20Hz tick 统一递减，到期移除。
 */
public class BuffState {
    public static final int BUFF_SPEED = 1; // bit0 移速 +40%
    public static final int BUFF_HASTE = 2; // bit1 攻速 +30%（攻击冷却 400ms -> ~300ms）
    public static final int BUFF_REGEN = 4; // bit2 每秒回血 5
    public static final int BUFF_SLOW = 8;  // bit3 减速（预留）

    public static final long DEFAULT_DURATION_MS = 15000L; // 占点获得 15 秒

    public final int buffId;   // buff 实例唯一编号
    public final int type;     // 位掩码类型（BUFF_*）
    public final float value;  // 效果数值（0.4 / 0.3 / 5 等）
    public long remainMs;      // 剩余时长（毫秒）

    public BuffState(int buffId, int type, float value, long remainMs) {
        this.buffId = buffId;
        this.type = type;
        this.value = value;
        this.remainMs = remainMs;
    }
}
