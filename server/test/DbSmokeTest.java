package com.game.server.db;

import com.game.protocol.GameProto;

import java.util.ArrayList;
import java.util.List;

/**
 * 持久层冒烟测试（不参与游戏进程，手动跑）：
 * 造一局假结算数据 -> 异步落库 -> 查回来校验 -> 再看一眼 HTTP 接口。
 *
 * 运行（在 server 目录下）：
 *   javac -encoding UTF-8 -cp "target/classes;target/lib/*" -d target/test-classes test\DbSmokeTest.java
 *   java -cp "target/classes;target/test-classes;target/lib/*" com.game.server.db.DbSmokeTest
 */
public class DbSmokeTest {

    public static void main(String[] args) throws Exception {
        MatchRecordStore store = MatchRecordStore.getInstance();
        store.init();
        RecordHttpServer http = new RecordHttpServer(store);
        http.start(store.httpPort());

        long endMs = System.currentTimeMillis();
        long startMs = endMs - 180000L;

        List<GameProto.ScoreEntry> entries = new ArrayList<GameProto.ScoreEntry>();
        entries.add(entry(10001L, "smokeA", 2, false, 120, 60, 60, 3, 1));
        entries.add(entry(10002L, "smokeB", 1, false, 90, 30, 60, 3, 2));
        entries.add(entry(90001L, "训练机", 0, true, 40, 20, 20, 1, 3));
        entries.add(entry(90002L, "训练机 2", 3, true, 10, 10, 0, 0, 4));

        int before = store.count();
        store.recordAsync("1001", 99, startMs, endMs, entries, 10001L);
        Thread.sleep(1200);
        int after = store.count();
        System.out.println("落库前 " + before + " 条，落库后 " + after + " 条，本次新增 " + (after - before));

        List<MatchRecord> got = store.recent(null, "smokeA", 5);
        for (MatchRecord r : got) System.out.println("  查回：" + r);

        List<MatchRecord> all = store.recent(null, null, 4);
        System.out.println("最近 4 条（不限玩家）：");
        for (MatchRecord r : all) System.out.println("  " + r.toJson());

        System.out.println("HTTP 已开在 " + store.httpPort() + "，可直接浏览器打开看列表页");
        Thread.sleep(1500);
        System.exit(0);
    }

    private static GameProto.ScoreEntry entry(long pid, String name, int classId, boolean bot,
                                             int total, int coin, int killScore,
                                             int kills, int deaths) {
        return GameProto.ScoreEntry.newBuilder()
                .setPlayerId(pid)
                .setPlayerName(name)
                .setClassId(classId)
                .setIsBot(bot)
                .setTotalScore(total)
                .setCoinScore(coin)
                .setKillScore(killScore)
                .setKills(kills)
                .setDeaths(deaths)
                .build();
    }
}
