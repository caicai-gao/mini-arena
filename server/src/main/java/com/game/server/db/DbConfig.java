package com.game.server.db;

import java.io.File;
import java.io.FileInputStream;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.Reader;
import java.util.Properties;

/**
 * 持久层配置读取。
 *
 * 查找顺序（先命中先用）：
 *   1. 系统属性 -Ddb.backend=mysql 等单项覆盖
 *   2. 工作目录下的 db.properties
 *   3. 工作目录 /server/db.properties、上级目录 /server/db.properties
 *   4. classpath 下的 db.properties
 *   5. 全都没有 -> 用内置默认值（默认 sqlite，保证发布包解压即用）
 *
 * 之所以要这么多回退：发布包里启动脚本可能从 server/ 或工程根目录启动，
 * 不能让"找不到配置文件"直接变成"服务端起不来"。
 */
public final class DbConfig {

    /** 后端类型：sqlite（默认，单文件免安装） / mysql（需自备 MySQL 服务） */
    public String backend = "sqlite";
    /** SQLite 数据文件相对路径（相对工作目录） */
    public String sqlitePath = "data/mini_arena.db";
    public String mysqlHost = "127.0.0.1";
    public int mysqlPort = 3306;
    public String mysqlDatabase = "mini_arena";
    public String mysqlUser = "root";
    public String mysqlPassword = "";
    /** 战绩查询 HTTP 端口，0 表示不启 */
    public int httpPort = 8081;

    private static final String[] CANDIDATES = {
            "db.properties",
            "server/db.properties",
            "../server/db.properties",
            "config/db.properties",
    };

    public static DbConfig load() {
        DbConfig cfg = new DbConfig();
        Properties p = new Properties();

        // 1. 文件查找
        File hit = null;
        for (String c : CANDIDATES) {
            File f = new File(c);
            if (f.isFile()) { hit = f; break; }
        }
        if (hit != null) {
            Reader r = null;
            try {
                r = new InputStreamReader(new FileInputStream(hit), "UTF-8");
                p.load(r);
            } catch (Exception e) {
                System.out.println("[持久层] 读取 " + hit.getAbsolutePath() + " 失败：" + e.getMessage());
            } finally {
                if (r != null) try { r.close(); } catch (Exception ignore) { }
            }
        } else {
            InputStream in = DbConfig.class.getClassLoader().getResourceAsStream("db.properties");
            if (in != null) {
                Reader r = null;
                try {
                    r = new InputStreamReader(in, "UTF-8");
                    p.load(r);
                } catch (Exception e) {
                    System.out.println("[持久层] 读取 classpath db.properties 失败：" + e.getMessage());
                } finally {
                    if (r != null) try { r.close(); } catch (Exception ignore) { }
                }
            }
        }

        // 2. 落地到字段
        cfg.backend = pick(p, "db.backend", cfg.backend, "DB_BACKEND");
        cfg.sqlitePath = pick(p, "db.sqlite.path", cfg.sqlitePath, "DB_SQLITE_PATH");
        cfg.mysqlHost = pick(p, "db.mysql.host", cfg.mysqlHost, "DB_MYSQL_HOST");
        cfg.mysqlPort = intOf(pick(p, "db.mysql.port", String.valueOf(cfg.mysqlPort), "DB_MYSQL_PORT"), cfg.mysqlPort);
        cfg.mysqlDatabase = pick(p, "db.mysql.database", cfg.mysqlDatabase, "DB_MYSQL_DATABASE");
        cfg.mysqlUser = pick(p, "db.mysql.user", cfg.mysqlUser, "DB_MYSQL_USER");
        cfg.mysqlPassword = pick(p, "db.mysql.password", cfg.mysqlPassword, "DB_MYSQL_PASSWORD");
        cfg.httpPort = intOf(pick(p, "db.http.port", String.valueOf(cfg.httpPort), "DB_HTTP_PORT"), cfg.httpPort);

        cfg.backend = cfg.backend.trim().toLowerCase();
        return cfg;
    }

    /** 系统属性 > 环境变量 > 配置文件 > 默认值 */
    private static String pick(Properties p, String key, String def, String envKey) {
        String sys = System.getProperty(key);
        if (sys != null && !sys.trim().isEmpty()) return sys.trim();
        String env = System.getenv(envKey);
        if (env != null && !env.trim().isEmpty()) return env.trim();
        String val = p.getProperty(key);
        if (val != null) return val.trim();
        return def;
    }

    private static int intOf(String s, int def) {
        try { return Integer.parseInt(s.trim()); } catch (Exception e) { return def; }
    }

    @Override
    public String toString() {
        if ("mysql".equals(backend)) {
            return "mysql://" + mysqlHost + ":" + mysqlPort + "/" + mysqlDatabase + " user=" + mysqlUser;
        }
        return "sqlite:" + sqlitePath;
    }
}
