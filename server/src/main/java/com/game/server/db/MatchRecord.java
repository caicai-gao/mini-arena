package com.game.server.db;

/**
 * 一条对局战绩记录：一局 × 一名参与者（真人和训练机都记，便于复盘人机混战）。
 */
public class MatchRecord {
    public String roomId;
    public int roundIndex;
    public long playerId;
    public String playerName;
    public int classId;
    public boolean bot;
    public int totalScore;
    public int coinScore;
    public int killScore;
    public int kills;
    public int deaths;
    /** 本局名次，从 1 开始 */
    public int rankNo;
    public boolean champion;
    public long matchStartMs;
    public long matchEndMs;
    public int durationSec;

    public String toJson() {
        StringBuilder sb = new StringBuilder(256);
        sb.append('{');
        sb.append("\"roomId\":\"").append(esc(roomId)).append("\",");
        sb.append("\"roundIndex\":").append(roundIndex).append(',');
        sb.append("\"playerId\":").append(playerId).append(',');
        sb.append("\"playerName\":\"").append(esc(playerName)).append("\",");
        sb.append("\"classId\":").append(classId).append(',');
        sb.append("\"bot\":").append(bot).append(',');
        sb.append("\"totalScore\":").append(totalScore).append(',');
        sb.append("\"coinScore\":").append(coinScore).append(',');
        sb.append("\"killScore\":").append(killScore).append(',');
        sb.append("\"kills\":").append(kills).append(',');
        sb.append("\"deaths\":").append(deaths).append(',');
        sb.append("\"rankNo\":").append(rankNo).append(',');
        sb.append("\"champion\":").append(champion).append(',');
        sb.append("\"durationSec\":").append(durationSec).append(',');
        sb.append("\"matchEndTime\":\"").append(RecordHttpServer.formatTime(matchEndMs)).append("\"");
        sb.append('}');
        return sb.toString();
    }

    private static String esc(String s) {
        if (s == null) return "";
        StringBuilder sb = new StringBuilder(s.length() + 8);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            if (c == '"' || c == '\\') sb.append('\\').append(c);
            else if (c == '\n') sb.append("\\n");
            else if (c < 0x20) sb.append(' ');
            else sb.append(c);
        }
        return sb.toString();
    }

    @Override
    public String toString() {
        return "第" + roundIndex + "局 房间" + roomId + " 名次" + rankNo + " "
                + playerName + "(" + playerId + ") 总分=" + totalScore
                + " 金币=" + coinScore + " 击杀=" + kills + " 死亡=" + deaths
                + (champion ? " [冠军]" : "");
    }
}
