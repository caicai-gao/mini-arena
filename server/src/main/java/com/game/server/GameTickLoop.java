package com.game.server;

import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;

/**
 * 20Hz 固定 tick 循环（服务端权威模拟驱动）。
 *
 * 用单线程 ScheduledExecutorService 以固定周期（50ms）调用 ArenaWorld.tick()，
 * 保证逻辑帧率与网络 IO 解耦、稳定可复现，便于客户端做插值平滑。
 *
 * 为什么用固定步长而不是按真实耗时 dt：
 *   固定步长让不同负载下的移动速度一致、可预测，也方便录制回放与对照测试。
 *   单线程执行还避免了 tick 之间的重入与锁竞争。
 */
public final class GameTickLoop {
    public static final GameTickLoop INSTANCE = new GameTickLoop();

    private ScheduledExecutorService scheduler;
    private volatile boolean running;

    private GameTickLoop() { }

    public static GameTickLoop getInstance() { return INSTANCE; }

    /** 启动固定 tick 循环；重复调用安全 */
    public synchronized void start() {
        if (running) return;
        scheduler = Executors.newSingleThreadScheduledExecutor(r -> {
            Thread t = new Thread(r, "game-tick-thread");
            t.setDaemon(true); // 守护线程，不阻塞 JVM 退出
            return t;
        });
        long periodMs = 1000L / ArenaWorld.TICK_RATE; // 20Hz -> 50ms
        scheduler.scheduleAtFixedRate(
                this::safeTick,
                0L, periodMs, TimeUnit.MILLISECONDS);
        running = true;
        System.out.println("[Tick] 已启动固定 tick 循环，" + ArenaWorld.TICK_RATE + "Hz（" + periodMs + "ms/帧）");
    }

    /** 停止 tick 循环（服务关闭时调用） */
    public synchronized void stop() {
        if (!running) return;
        running = false;
        scheduler.shutdownNow();
        scheduler = null;
        System.out.println("[Tick] 已停止 tick 循环");
    }

    /** 单次 tick 异常不让整个定时任务停摆，打日志后继续下一帧 */
    private void safeTick() {
        try {
            ArenaWorld.getInstance().tick();
        } catch (Exception e) {
            System.err.println("[Tick] 执行异常: " + e.getMessage());
            e.printStackTrace();
        }
    }
}
