package com.game.server.db;

import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpHandler;
import com.sun.net.httpserver.HttpServer;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.io.UnsupportedEncodingException;
import java.net.InetSocketAddress;
import java.net.URLDecoder;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.concurrent.Executors;

/**
 * 战绩查询 HTTP 接口（JDK 自带 HttpServer，零额外依赖）。
 *
 *   GET /health                     健康检查：后端类型、记录总数
 *   GET /records?player=alice&limit=10   查某玩家最近战绩（不传 player 则查全服最近战绩）
 *   GET /                           浏览器里直接看的战绩列表页
 *
 * 开这个端口只是为了"看得见数据"：不改动游戏协议、不动客户端，
 * 打完一局刷新网页就能看到刚写进库的记录。
 */
public final class RecordHttpServer {

    private static final String CHARSET = "UTF-8";
    private final MatchRecordStore store;
    private HttpServer server;

    public RecordHttpServer(MatchRecordStore store) {
        this.store = store;
    }

    /** 启动失败只打日志，绝不影响游戏主服务 */
    public void start(int port) {
        if (port <= 0) return;
        try {
            server = HttpServer.create(new InetSocketAddress(port), 0);
            server.createContext("/health", new HealthHandler());
            server.createContext("/records", new RecordsHandler());
            server.createContext("/", new PageHandler());
            server.setExecutor(Executors.newFixedThreadPool(2));
            server.start();
            System.out.println("[持久层] 战绩查询已开启：http://127.0.0.1:" + port + "/");
        } catch (Throwable e) {
            // 这里必须兜 Throwable：运行环境若缺 jdk.httpserver 模块会抛 NoClassDefFoundError，
            // 那是 Error 不是 Exception，漏掉就会把整个游戏服务器带崩。
            System.out.println("[持久层] 战绩查询端口 " + port + " 启动失败（" + e + "），不影响游戏");
            server = null;
        }
    }

    public void stop() {
        if (server != null) server.stop(0);
    }

    // ---------------- handlers ----------------

    private final class HealthHandler implements HttpHandler {
        @Override
        public void handle(HttpExchange ex) throws IOException {
            StringBuilder sb = new StringBuilder(128);
            sb.append("{\"status\":\"ok\",\"backend\":\"").append(store.backendName()).append("\"");
            try {
                sb.append(",\"records\":").append(store.count());
            } catch (Exception e) {
                sb.append(",\"records\":-1");
            }
            sb.append(",\"written\":").append(store.writtenCount());
            sb.append(",\"failed\":").append(store.failedCount());
            sb.append('}');
            write(ex, 200, "application/json; charset=" + CHARSET, sb.toString());
        }
    }

    private final class RecordsHandler implements HttpHandler {
        @Override
        public void handle(HttpExchange ex) throws IOException {
            Map<String, String> q = query(ex.getRequestURI().getRawQuery());
            String player = q.get("player");
            int limit = 10;
            try {
                if (q.get("limit") != null) limit = Integer.parseInt(q.get("limit"));
            } catch (Exception ignore) { }
            if (limit <= 0 || limit > 200) limit = 10;

            StringBuilder sb = new StringBuilder(1024);
            sb.append("{\"backend\":\"").append(store.backendName()).append("\",\"records\":[");
            try {
                List<MatchRecord> list = store.recent(null, player, limit);
                for (int i = 0; i < list.size(); i++) {
                    if (i > 0) sb.append(',');
                    sb.append(list.get(i).toJson());
                }
                sb.append("]}");
                write(ex, 200, "application/json; charset=" + CHARSET, sb.toString());
            } catch (Exception e) {
                write(ex, 500, "application/json; charset=" + CHARSET,
                        "{\"error\":\"" + e.getMessage() + "\"}");
            }
        }
    }

    private final class PageHandler implements HttpHandler {
        @Override
        public void handle(HttpExchange ex) throws IOException {
            String path = ex.getRequestURI().getPath();
            if (!"/".equals(path) && !"/index.html".equals(path)) {
                write(ex, 404, "text/plain; charset=" + CHARSET, "404");
                return;
            }
            Map<String, String> q = query(ex.getRequestURI().getRawQuery());
            String player = q.get("player");
            int limit = 30;
            try {
                if (q.get("limit") != null) limit = Integer.parseInt(q.get("limit"));
            } catch (Exception ignore) { }
            if (limit <= 0 || limit > 200) limit = 30;

            StringBuilder rows = new StringBuilder(2048);
            int total = 0;
            try {
                total = store.count();
                List<MatchRecord> list = store.recent(null, player, limit);
                if (list.isEmpty()) {
                    rows.append("<tr><td colspan=\"9\" class=\"empty\">还没有对局记录，先打一局</td></tr>");
                }
                for (MatchRecord r : list) {
                    rows.append("<tr>")
                        .append("<td>").append(formatTime(r.matchEndMs)).append("</td>")
                        .append("<td>").append(esc(r.roomId)).append("</td>")
                        .append("<td class=\"num\">").append(r.roundIndex).append("</td>")
                        .append("<td>").append(esc(r.playerName)).append(r.bot ? " <span class=\"bot\">AI</span>" : "").append("</td>")
                        .append("<td class=\"num\">").append(r.rankNo).append(r.champion ? " <span class=\"champ\">冠</span>" : "").append("</td>")
                        .append("<td class=\"num\">").append(r.totalScore).append("</td>")
                        .append("<td class=\"num\">").append(r.coinScore).append("</td>")
                        .append("<td class=\"num\">").append(r.kills).append(" / ").append(r.deaths).append("</td>")
                        .append("<td class=\"num\">").append(r.durationSec).append("s</td>")
                        .append("</tr>");
                }
            } catch (Exception e) {
                rows.append("<tr><td colspan=\"9\" class=\"empty\">查询失败：").append(esc(e.getMessage())).append("</td></tr>");
            }

            String title = player == null || player.isEmpty() ? "全服最近对局" : ("玩家 " + esc(player) + " 的战绩");
            String html = "<!DOCTYPE html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">"
                    + "<title>迷你竞技场 · 战绩</title><style>"
                    + "*{box-sizing:border-box}body{margin:0;padding:28px 20px;font-family:-apple-system,'Microsoft YaHei',sans-serif;"
                    + "background:#0f1420;color:#e6ebf5}"
                    + "h1{font-size:19px;margin:0 0 6px}"
                    + ".meta{font-size:12px;color:#8b97ab;margin-bottom:18px}"
                    + ".meta b{color:#5ad0a0;font-weight:600}"
                    + "table{width:100%;border-collapse:collapse;font-size:13px;background:#161d2c;border-radius:8px;overflow:hidden}"
                    + "th,td{padding:10px 12px;text-align:left;border-bottom:1px solid #222c3e}"
                    + "th{background:#1c2436;font-weight:600;font-size:12px;color:#a8b5c9;letter-spacing:.4px}"
                    + "tr:last-child td{border-bottom:none}tbody tr:hover{background:#1a2334}"
                    + "td.num{text-align:right;font-variant-numeric:tabular-nums}"
                    + ".bot{font-size:10px;color:#7b8aa3;border:1px solid #35405a;border-radius:3px;padding:0 3px}"
                    + ".champ{font-size:10px;color:#ffd166;border:1px solid #6b5620;border-radius:3px;padding:0 3px}"
                    + ".empty{text-align:center;color:#6f7c92;padding:28px}"
                    + ".foot{margin-top:14px;font-size:11px;color:#5f6b80}"
                    + "code{background:#1b2334;padding:1px 5px;border-radius:3px;color:#8fb8ff}"
                    + "</style></head><body>"
                    + "<h1>迷你竞技场 · 对局战绩</h1>"
                    + "<div class=\"meta\">存储后端 <b>" + store.backendName() + "</b>　累计记录 <b>" + total + "</b> 条　"
                    + "当前视图：" + title + "</div>"
                    + "<table><thead><tr><th>结束时间</th><th>房间</th><th class=\"num\">局</th><th>玩家</th>"
                    + "<th class=\"num\">名次</th><th class=\"num\">总分</th><th class=\"num\">金币</th>"
                    + "<th class=\"num\">击杀/死亡</th><th class=\"num\">时长</th></tr></thead><tbody>"
                    + rows + "</tbody></table>"
                    + "<div class=\"foot\">接口：<code>/records?player=账号&amp;limit=10</code>　<code>/health</code></div>"
                    + "</body></html>";
            write(ex, 200, "text/html; charset=" + CHARSET, html);
        }
    }

    // ---------------- utils ----------------

    private static void write(HttpExchange ex, int code, String contentType, String body) throws IOException {
        byte[] bytes = body.getBytes(CHARSET);
        ex.getResponseHeaders().set("Content-Type", contentType);
        ex.getResponseHeaders().set("Cache-Control", "no-store");
        ex.sendResponseHeaders(code, bytes.length);
        OutputStream os = ex.getResponseBody();
        try {
            os.write(bytes);
        } finally {
            os.close();
        }
    }

    private static Map<String, String> query(String raw) throws UnsupportedEncodingException {
        Map<String, String> map = new HashMap<String, String>();
        if (raw == null || raw.isEmpty()) return map;
        for (String pair : raw.split("&")) {
            int eq = pair.indexOf('=');
            if (eq <= 0) continue;
            String k = URLDecoder.decode(pair.substring(0, eq), CHARSET);
            String v = URLDecoder.decode(pair.substring(eq + 1), CHARSET);
            map.put(k, v);
        }
        return map;
    }

    static String formatTime(long ms) {
        if (ms <= 0) return "-";
        return new SimpleDateFormat("MM-dd HH:mm:ss").format(new Date(ms));
    }

    private static String esc(String s) {
        if (s == null) return "";
        StringBuilder sb = new StringBuilder(s.length() + 8);
        for (int i = 0; i < s.length(); i++) {
            char c = s.charAt(i);
            switch (c) {
                case '<': sb.append("&lt;"); break;
                case '>': sb.append("&gt;"); break;
                case '&': sb.append("&amp;"); break;
                case '"': sb.append("&quot;"); break;
                default: sb.append(c);
            }
        }
        return sb.toString();
    }

    /** 读取请求体（当前不用，保留给后续 POST 扩展） */
    @SuppressWarnings("unused")
    private static String readBody(HttpExchange ex) throws IOException {
        InputStream in = ex.getRequestBody();
        ByteArrayOutputStream bos = new ByteArrayOutputStream();
        byte[] buf = new byte[1024];
        int n;
        while ((n = in.read(buf)) > 0) bos.write(buf, 0, n);
        return new String(bos.toByteArray(), CHARSET);
    }
}
