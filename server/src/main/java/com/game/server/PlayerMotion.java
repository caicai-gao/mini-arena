package com.game.server;

/**
 * 单个玩家的运动状态（服务端权威）。
 *
 * 线程模型说明：
 *   - moveX / moveY 由 Netty 的 IO 线程在收到 MoveInputReq 时写入，用 volatile 保证可见性；
 *   - x / y / facing 只在唯一的 tick 线程中读写，因此无需加锁；
 *   - 通过这种「输入与模拟分离」的设计，避免了 IO 线程与 tick 线程竞争，
 *     既保证线程安全，又不需要粗粒度的 synchronized。
 *
 * 客户端只上报方向，本类负责按固定 dt 结算坐标并限制在竞技场内，
 * 绝不信任客户端发来的任何坐标。
 */
public class PlayerMotion {
    private volatile int moveX;
    private volatile int moveY;

    private float x;
    private float y;
    private float facing; // 朝向（弧度），静止时保持上一次朝向

    /** 初始出生位置：按 playerId 均匀分布在出生圆环上，避免所有玩家重叠在原点 */
    public PlayerMotion(long playerId) {
        double angle = (playerId % 8) * (Math.PI / 4.0);
        this.x = (float) (Math.cos(angle) * 3.0);
        this.y = (float) (Math.sin(angle) * 3.0);
        this.facing = (float) angle;
    }

    /** 更新客户端上报的移动方向（取值 -1 / 0 / 1） */
    public void setInput(int moveX, int moveY) {
        this.moveX = clampToDirection(moveX);
        this.moveY = clampToDirection(moveY);
    }

    /** 防止非法协议值导致速度异常 */
    private static int clampToDirection(int v) {
        if (v > 0) return 1;
        if (v < 0) return -1;
        return 0;
    }

    /**
     * 推进一个固定 tick：按输入方向计算新坐标，并做斜向归一化与竞技场边界限制。
     *
     * @param dt       固定时间步长（秒），例如 1/20
     * @param speed    移动速度（单位/秒）
     * @param halfSize 竞技场半边长，坐标被限制在 [-halfSize, halfSize]
     */
    public void step(float dt, float speed, float halfSize) {
        int dx = moveX;
        int dy = moveY;

        if (dx != 0 || dy != 0) {
            float len = (float) Math.sqrt(dx * dx + dy * dy);
            float vx = dx / len; // 斜向移动归一化，保证对角线不比直线更快
            float vy = dy / len;

            x += vx * speed * dt;
            y += vy * speed * dt;
            facing = (float) Math.atan2(vy, vx);

            // 竞技场边界限制：把坐标钳制在方形 arena 内
            x = clamp(x, -halfSize, halfSize);
            y = clamp(y, -halfSize, halfSize);
        }
        // 静止时不改变坐标与朝向，服务端位置始终稳定
    }

    private static float clamp(float v, float min, float max) {
        return Math.max(min, Math.min(max, v));
    }

    public float getX() { return x; }
    public float getY() { return y; }
    public float getFacing() { return facing; }
}
