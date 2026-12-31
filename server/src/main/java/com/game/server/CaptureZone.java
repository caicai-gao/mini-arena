package com.game.server;

import java.util.HashMap;
import java.util.Map;

/**
 * 占点能量柱（服务端权威）：
 *   - 固定位置与半径，站圈内累计满 2 秒即占领成功，获得对应 buff 15 秒；
 *   - 同一玩家重复占领刷新时长；走出圈则计时清零；
 *   - 记录每个玩家在圈内的累计秒数，便于广播占领进度（可选扩展）。
 */
public class CaptureZone {
    public static final float RADIUS = 1.5f;
    public static final float CAPTURE_SECONDS = 2.0f;

    public final int zoneId;
    public final float x;
    public final float y;
    public final int buffType;    // 对应 BuffState.BUFF_* 位掩码
    public final float buffValue;

    // playerId -> 在当前圈内的累计秒数（走出圈清零）
    private final Map<Long, Float> progress = new HashMap<>();

    public CaptureZone(int zoneId, float x, float y, int buffType, float buffValue) {
        this.zoneId = zoneId;
        this.x = x;
        this.y = y;
        this.buffType = buffType;
        this.buffValue = buffValue;
    }

    /** 判断玩家坐标是否落在圈内 */
    public boolean contains(float px, float py) {
        float dx = px - x;
        float dy = py - y;
        return dx * dx + dy * dy <= RADIUS * RADIUS;
    }

    /** 累计某玩家在圈内的时间，返回本次是否刚好达成占领 */
    public boolean accumulate(long playerId, float dtSeconds) {
        float now = progress.getOrDefault(playerId, 0f) + dtSeconds;
        if (now >= CAPTURE_SECONDS) {
            progress.put(playerId, 0f); // 占领后清零，重复占领需重新站满 2 秒（buff 刷新）
            return true;
        }
        progress.put(playerId, now);
        return false;
    }

    /** 走出圈时清零该玩家的累计进度 */
    public void reset(long playerId) {
        progress.remove(playerId);
    }

    public float getProgress(long playerId) {
        return progress.getOrDefault(playerId, 0f);
    }
}
