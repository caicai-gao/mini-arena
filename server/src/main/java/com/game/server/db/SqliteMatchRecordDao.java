package com.game.server.db;

import java.io.File;
import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.Statement;
import java.util.ArrayList;
import java.util.List;

/**
 * SQLite 实现：数据落在单个文件里（默认 data/mini_arena.db），
 * 不需要装任何数据库服务，跟着程序一起走 —— 这是发布包默认后端。
 *
 * 用 WAL + synchronous=NORMAL：写入不阻塞读，掉电最多丢最后一条事务，
 * 对"战绩存档"这种非金融数据是合适的取舍。
 */
public class SqliteMatchRecordDao implements MatchRecordDao {

    private static final String CREATE_TABLE =
            "CREATE TABLE IF NOT EXISTS match_record ("
          + "  id            INTEGER PRIMARY KEY AUTOINCREMENT,"
          + "  room_id       TEXT    NOT NULL,"
          + "  round_index   INTEGER NOT NULL,"
          + "  player_id     INTEGER NOT NULL,"
          + "  player_name   TEXT    NOT NULL,"
          + "  class_id      INTEGER NOT NULL,"
          + "  is_bot        INTEGER NOT NULL DEFAULT 0,"
          + "  total_score   INTEGER NOT NULL,"
          + "  coin_score    INTEGER NOT NULL,"
          + "  kill_score    INTEGER NOT NULL,"
          + "  kills         INTEGER NOT NULL,"
          + "  deaths        INTEGER NOT NULL,"
          + "  rank_no       INTEGER NOT NULL,"
          + "  is_champion   INTEGER NOT NULL DEFAULT 0,"
          + "  match_start_ms INTEGER NOT NULL,"
          + "  match_end_ms  INTEGER NOT NULL,"
          + "  duration_sec  INTEGER NOT NULL,"
          + "  created_at    TEXT    NOT NULL DEFAULT (datetime('now','localtime'))"
          + ")";

    private static final String CREATE_IDX_PLAYER =
            "CREATE INDEX IF NOT EXISTS idx_match_player ON match_record(player_id, match_end_ms)";
    private static final String CREATE_IDX_END =
            "CREATE INDEX IF NOT EXISTS idx_match_end ON match_record(match_end_ms)";

    private static final String INSERT =
            "INSERT INTO match_record (room_id, round_index, player_id, player_name, class_id, is_bot,"
          + " total_score, coin_score, kill_score, kills, deaths, rank_no, is_champion,"
          + " match_start_ms, match_end_ms, duration_sec) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)";

    private final String path;
    private Connection conn;

    public SqliteMatchRecordDao(String path) {
        this.path = path;
    }

    @Override
    public String name() {
        return "sqlite";
    }

    @Override
    public void init() throws Exception {
        File f = new File(path);
        File parent = f.getAbsoluteFile().getParentFile();
        if (parent != null && !parent.exists() && !parent.mkdirs()) {
            throw new IllegalStateException("无法创建数据目录：" + parent.getAbsolutePath());
        }
        Class.forName("org.sqlite.JDBC");
        conn = DriverManager.getConnection("jdbc:sqlite:" + f.getAbsolutePath());
        Statement st = conn.createStatement();
        try {
            st.execute("PRAGMA journal_mode=WAL");
            st.execute("PRAGMA synchronous=NORMAL");
            st.execute(CREATE_TABLE);
            st.execute(CREATE_IDX_PLAYER);
            st.execute(CREATE_IDX_END);
        } finally {
            st.close();
        }
    }

    @Override
    public void saveBatch(List<MatchRecord> batch) throws Exception {
        if (batch == null || batch.isEmpty()) return;
        boolean auto = conn.getAutoCommit();
        conn.setAutoCommit(false);
        PreparedStatement ps = conn.prepareStatement(INSERT);
        try {
            for (MatchRecord r : batch) {
                ps.setString(1, r.roomId);
                ps.setInt(2, r.roundIndex);
                ps.setLong(3, r.playerId);
                ps.setString(4, r.playerName);
                ps.setInt(5, r.classId);
                ps.setInt(6, r.bot ? 1 : 0);
                ps.setInt(7, r.totalScore);
                ps.setInt(8, r.coinScore);
                ps.setInt(9, r.killScore);
                ps.setInt(10, r.kills);
                ps.setInt(11, r.deaths);
                ps.setInt(12, r.rankNo);
                ps.setInt(13, r.champion ? 1 : 0);
                ps.setLong(14, r.matchStartMs);
                ps.setLong(15, r.matchEndMs);
                ps.setInt(16, r.durationSec);
                ps.addBatch();
            }
            ps.executeBatch();
            conn.commit();
        } catch (Exception e) {
            try { conn.rollback(); } catch (Exception ignore) { }
            throw e;
        } finally {
            ps.close();
            conn.setAutoCommit(auto);
        }
    }

    @Override
    public List<MatchRecord> queryRecent(Long playerId, String playerName, int limit) throws Exception {
        StringBuilder sql = new StringBuilder(
                "SELECT room_id, round_index, player_id, player_name, class_id, is_bot,"
              + " total_score, coin_score, kill_score, kills, deaths, rank_no, is_champion,"
              + " match_start_ms, match_end_ms, duration_sec FROM match_record WHERE 1=1");
        List<Object> args = new ArrayList<Object>();
        if (playerId != null) {
            sql.append(" AND player_id = ?");
            args.add(playerId);
        }
        if (playerName != null && !playerName.trim().isEmpty()) {
            sql.append(" AND player_name = ?");
            args.add(playerName.trim());
        }
        sql.append(" ORDER BY match_end_ms DESC, id DESC LIMIT ?");
        args.add(limit <= 0 ? 10 : limit);

        PreparedStatement ps = conn.prepareStatement(sql.toString());
        try {
            for (int i = 0; i < args.size(); i++) {
                Object a = args.get(i);
                if (a instanceof Long) ps.setLong(i + 1, (Long) a);
                else if (a instanceof Integer) ps.setInt(i + 1, (Integer) a);
                else ps.setString(i + 1, String.valueOf(a));
            }
            ResultSet rs = ps.executeQuery();
            List<MatchRecord> list = new ArrayList<MatchRecord>();
            try {
                while (rs.next()) list.add(read(rs));
            } finally {
                rs.close();
            }
            return list;
        } finally {
            ps.close();
        }
    }

    @Override
    public int count() throws Exception {
        Statement st = conn.createStatement();
        try {
            ResultSet rs = st.executeQuery("SELECT COUNT(*) FROM match_record");
            try {
                return rs.next() ? rs.getInt(1) : 0;
            } finally {
                rs.close();
            }
        } finally {
            st.close();
        }
    }

    @Override
    public void close() {
        if (conn != null) {
            try { conn.close(); } catch (Exception ignore) { }
            conn = null;
        }
    }

    private static MatchRecord read(ResultSet rs) throws Exception {
        MatchRecord r = new MatchRecord();
        r.roomId = rs.getString("room_id");
        r.roundIndex = rs.getInt("round_index");
        r.playerId = rs.getLong("player_id");
        r.playerName = rs.getString("player_name");
        r.classId = rs.getInt("class_id");
        r.bot = rs.getInt("is_bot") != 0;
        r.totalScore = rs.getInt("total_score");
        r.coinScore = rs.getInt("coin_score");
        r.killScore = rs.getInt("kill_score");
        r.kills = rs.getInt("kills");
        r.deaths = rs.getInt("deaths");
        r.rankNo = rs.getInt("rank_no");
        r.champion = rs.getInt("is_champion") != 0;
        r.matchStartMs = rs.getLong("match_start_ms");
        r.matchEndMs = rs.getLong("match_end_ms");
        r.durationSec = rs.getInt("duration_sec");
        return r;
    }
}
