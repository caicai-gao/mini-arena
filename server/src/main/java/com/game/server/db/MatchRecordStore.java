package com.game.server.db;

import com.game.protocol.GameProto;

import java.util.ArrayList;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.ThreadFactory;
import java.util.concurrent.atomic.AtomicLong;

/**
 * 战绩持久化门面：对上层只暴露 recordAsync / recent / count。
 *
 * 三个关键取舍：
 *   1. 异步写：20Hz tick 线程里绝不做磁盘 IO，落库丢给单线程队列，
 *      数据库抖动最多让"写得晚一点"，不会把 tick 拖到掉帧；
 *   2. 自动降级：配置写 mysql 但连不上时，自动退回 SQLite 并打警告，
 *      保证发布包在没装 MySQL 的机器上依然双击即用；
 *   3. 读写互斥：JDBC Connection 不是线程安全的，写线程与 HTTP 查询线程
 *      共享一条连接，用一把锁串行化，代价可忽略（写少读更少，都很短）。
 */
public final class MatchRecordStore {

    private static final MatchRecordStore INSTANCE = new MatchRecordStore();

    private final Object lock = new Object();
    private MatchRecordDao dao;
    private DbConfig cfg;
    private ExecutorService writer;
    private volatile boolean ready = false;

    private final AtomicLong queued = new AtomicLong();
    private final AtomicLong written = new AtomicLong();
    private final AtomicLong failed = new AtomicLong();

    private MatchRecordStore() { }

    public static MatchRecordStore getInstance() { return INSTANCE; }

    /** 初始化：装载配置、连库、建表、起写线程。失败不抛异常，服务端照常启动。 */
    public void init() {
        if (ready) return;
        cfg = DbConfig.load();
        System.out.println("[持久层] 配置 " + cfg + "，战绩查询端口 " + cfg.httpPort);

        MatchRecordDao chosen = null;
        if ("mysql".equals(cfg.backend)) {
            MySqlMatchRecordDao mysql = new MySqlMatchRecordDao(cfg);
            try {
                mysql.init();
                chosen = mysql;
            } catch (Exception e) {
                System.out.println("[持久层] MySQL 连接失败（" + e.getMessage() + "），自动降级为 SQLite");
                try { mysql.close(); } catch (Exception ignore) { }
                cfg.backend = "sqlite";
            }
        }
        if (chosen == null) {
            SqliteMatchRecordDao sqlite = new SqliteMatchRecordDao(cfg.sqlitePath);
            try {
                sqlite.init();
                chosen = sqlite;
            } catch (Exception e) {
                System.out.println("[持久层] SQLite 初始化失败，战绩只打印日志不落库：" + e.getMessage());
                try { sqlite.close(); } catch (Exception ignore) { }
                return;
            }
        }

        dao = chosen;
        writer = Executors.newSingleThreadExecutor(new ThreadFactory() {
            @Override
            public Thread newThread(Runnable r) {
                Thread t = new Thread(r, "match-record-writer");
                t.setDaemon(true);
                return t;
            }
        });
        ready = true;
        try {
            System.out.println("[持久层] 就绪，后端=" + dao.name() + "，历史战绩 " + dao.count() + " 条");
        } catch (Exception e) {
            System.out.println("[持久层] 就绪，后端=" + dao.name());
        }
    }

    public boolean isReady() { return ready; }

    public String backendName() { return dao == null ? "none" : dao.name(); }

    /** 战绩查询 HTTP 端口，0 表示关闭 */
    public int httpPort() { return cfg == null ? 0 : cfg.httpPort; }

    public long writtenCount() { return written.get(); }
    public long failedCount() { return failed.get(); }

    /**
     * 一局结束后调用：把本局全部参与者（含训练机）组装成记录异步落库。
     * 在 tick 线程调用，但本方法只做内存组装 + 丢队列，耗时几十微秒。
     *
     * @param entries 已按名次排好序的计分条目
     */
    public void recordAsync(String roomId, int roundIndex, long startMs, long endMs,
                            List<GameProto.ScoreEntry> entries, long championId) {
        if (!ready || entries == null || entries.isEmpty()) return;

        final List<MatchRecord> batch = new ArrayList<MatchRecord>(entries.size());
        int rank = 1;
        int durationSec = (int) Math.max(0L, (endMs - startMs) / 1000L);
        for (GameProto.ScoreEntry e : entries) {
            MatchRecord r = new MatchRecord();
            r.roomId = roomId;
            r.roundIndex = roundIndex;
            r.playerId = e.getPlayerId();
            r.playerName = e.getPlayerName();
            r.classId = e.getClassId();
            r.bot = e.getIsBot();
            r.totalScore = e.getTotalScore();
            r.coinScore = e.getCoinScore();
            r.killScore = e.getKillScore();
            r.kills = e.getKills();
            r.deaths = e.getDeaths();
            r.rankNo = rank++;
            r.champion = (championId != 0L && e.getPlayerId() == championId);
            r.matchStartMs = startMs;
            r.matchEndMs = endMs;
            r.durationSec = durationSec;
            batch.add(r);
        }

        queued.addAndGet(batch.size());
        writer.submit(new Runnable() {
            @Override
            public void run() {
                try {
                    synchronized (lock) {
                        dao.saveBatch(batch);
                    }
                    written.addAndGet(batch.size());
                    System.out.println("[持久层] 落库 " + batch.size() + " 条（房间 "
                            + batch.get(0).roomId + " 第 " + batch.get(0).roundIndex + " 局）");
                } catch (Exception e) {
                    failed.addAndGet(batch.size());
                    System.out.println("[持久层] 落库失败 " + batch.size() + " 条：" + e.getMessage());
                }
            }
        });
    }

    /** 最近战绩查询，供 HTTP 接口使用 */
    public List<MatchRecord> recent(Long playerId, String playerName, int limit) throws Exception {
        if (!ready) return new ArrayList<MatchRecord>();
        synchronized (lock) {
            return dao.queryRecent(playerId, playerName, limit);
        }
    }

    public int count() throws Exception {
        if (!ready) return 0;
        synchronized (lock) {
            return dao.count();
        }
    }

    public void shutdown() {
        if (writer != null) writer.shutdown();
        if (dao != null) {
            try { dao.close(); } catch (Exception ignore) { }
        }
        ready = false;
    }
}
