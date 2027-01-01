package com.game.server.db;

import java.io.Closeable;
import java.util.List;

/**
 * 战绩存储接口。SQLite（默认、免安装）与 MySQL（可选）各有一套实现，
 * 上层只依赖这个接口，换库只改 db.properties 里的 db.backend。
 */
public interface MatchRecordDao extends Closeable {

    /** 后端名称，用于日志与 /health 展示 */
    String name();

    /** 建库建表（幂等，可重复调用） */
    void init() throws Exception;

    /** 批量写入一局的全部参赛者，需在同一个事务里，避免半局脏数据 */
    void saveBatch(List<MatchRecord> batch) throws Exception;

    /**
     * 查最近战绩。
     * @param playerId   玩家 ID，null 表示不限
     * @param playerName 玩家名（账号），null 表示不限
     * @param limit      条数上限
     */
    List<MatchRecord> queryRecent(Long playerId, String playerName, int limit) throws Exception;

    /** 全表记录数，健康检查用 */
    int count() throws Exception;
}
