package com.game.server.db;

import java.sql.Connection;
import java.sql.DriverManager;
import java.sql.PreparedStatement;
import java.sql.ResultSet;
import java.sql.Statement;
import java.util.ArrayList;
import java.util.List;

/**
 * MySQL 实现：连本机或远端 MySQL 8，库表结构与 sql/schema_mysql.sql 一致。
 *
 * 连接串带 useSSL=false、serverTimezone=Asia/Shanghai、rewriteBatchedStatements=true，
 * 最后一项让 executeBatch 合并成多值 INSERT，一局 4 条记录只发一次往返。
 */
public class MySqlMatchRecordDao implements MatchRecordDao {

    private static final String CREATE_TABLE =
            "CREATE TABLE IF NOT EXISTS match_record ("
          + "  id             BIGINT       NOT NULL AUTO_INCREMENT,"
          + "  room_id        VARCHAR(16)  NOT NULL,"
          + "  round_index    INT          NOT NULL,"
          + "  player_id      BIGINT       NOT NULL,"
          + "  player_name    VARCHAR(64)  NOT NULL,"
          + "  class_id       INT          NOT NULL,"
          + "  is_bot         TINYINT      NOT NULL DEFAULT 0,"
          + "  total_score    INT          NOT NULL,"
          + "  coin_score     INT          NOT NULL,"
          + "  kill_score     INT          NOT NULL,"
          + "  kills          INT          NOT NULL,"
          + "  deaths         INT          NOT NULL,"
          + "  rank_no        INT          NOT NULL,"
          + "  is_champion    TINYINT      NOT NULL DEFAULT 0,"
          + "  match_start_ms BIGINT       NOT NULL,"
          + "  match_end_ms   BIGINT       NOT NULL,"
          + "  duration_sec   INT          NOT NULL,"
          + "  created_at     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,"
          + "  PRIMARY KEY (id),"
          + "  KEY idx_match_player (player_id, match_end_ms),"
          + "  KEY idx_match_end (match_end_ms)"
          + ") ENGINE=InnoDB DEFAULT CHARSET=utf8mb4";

    private static final String INSERT =
            "INSERT INTO match_record (room_id, round_index, player_id, player_name, class_id, is_bot,"
          + " total_score, coin_score, kill_score, kills, deaths, rank_no, is_champion,"
          + " match_start_ms, match_end_ms, duration_sec) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)";

    private final DbConfig cfg;
    private Connection conn;

    public MySqlMatchRecordDao(DbConfig cfg) {
        this.cfg = cfg;
    }

    @Override
    public String name() {
        return "mysql";
    }

    @Override
    public void init() throws Exception {
        Class.forName("com.mysql.cj.jdbc.Driver");
        String base = "jdbc:mysql://" + cfg.mysqlHost + ":" + cfg.mysqlPort + "/"
                + cfg.mysqlDatabase
                + "?useSSL=false&allowPublicKeyRetrieval=true&serverTimezone=Asia/Shanghai"
                + "&characterEncoding=utf8&rewriteBatchedStatements=true&connectTimeout=3000&socketTimeout=8000";
        conn = DriverManager.getConnection(base, cfg.mysqlUser, cfg.mysqlPassword);
        Statement st = conn.createStatement();
        try {
            st.execute(CREATE_TABLE);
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
