-- 《迷你竞技场》对局战绩表（MySQL 8）
-- 用法：mysql -u root -p < schema_mysql.sql
-- 服务端启动时也会自动 CREATE TABLE IF NOT EXISTS，这个脚本主要用于手动建库和查看数据结构。

CREATE DATABASE IF NOT EXISTS mini_arena
  DEFAULT CHARACTER SET utf8mb4
  DEFAULT COLLATE utf8mb4_general_ci;

USE mini_arena;

-- 一局 × 一名参与者一行：真人和训练机都记，方便复盘人机混战的平均表现
CREATE TABLE IF NOT EXISTS match_record (
  id             BIGINT       NOT NULL AUTO_INCREMENT  COMMENT '自增主键',
  room_id        VARCHAR(16)  NOT NULL                 COMMENT '房间号',
  round_index    INT          NOT NULL                 COMMENT '房间内第几局',
  player_id      BIGINT       NOT NULL                 COMMENT '玩家 ID（训练机从 90001 起）',
  player_name    VARCHAR(64)  NOT NULL                 COMMENT '玩家账号 / 训练机名',
  class_id       INT          NOT NULL                 COMMENT '职业：0 战士 1 刺客 2 法师 3 坦克',
  is_bot         TINYINT      NOT NULL DEFAULT 0       COMMENT '1=训练机',
  total_score    INT          NOT NULL                 COMMENT '总积分',
  coin_score     INT          NOT NULL                 COMMENT '金币积分',
  kill_score     INT          NOT NULL                 COMMENT '击杀积分（含连杀倍数）',
  kills          INT          NOT NULL                 COMMENT '击杀数',
  deaths         INT          NOT NULL                 COMMENT '死亡数',
  rank_no        INT          NOT NULL                 COMMENT '本局名次，从 1 开始',
  is_champion    TINYINT      NOT NULL DEFAULT 0       COMMENT '1=冠军',
  match_start_ms BIGINT       NOT NULL                 COMMENT '本局开始时间戳（毫秒）',
  match_end_ms   BIGINT       NOT NULL                 COMMENT '本局结束时间戳（毫秒）',
  duration_sec   INT          NOT NULL                 COMMENT '本局时长（秒）',
  created_at     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP COMMENT '入库时间',
  PRIMARY KEY (id),
  KEY idx_match_player (player_id, match_end_ms),
  KEY idx_match_end (match_end_ms)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COMMENT='对局战绩';

-- 常用查询：某玩家最近 10 局
-- SELECT player_name, round_index, total_score, coin_score, kills, deaths, rank_no,
--        FROM_UNIXTIME(match_end_ms/1000) AS end_time
-- FROM match_record WHERE player_name = 'alice'
-- ORDER BY match_end_ms DESC LIMIT 10;

-- 常用查询：冠军榜
-- SELECT player_name, COUNT(*) AS champion_times
-- FROM match_record WHERE is_champion = 1
-- GROUP BY player_name ORDER BY champion_times DESC;

-- 常用查询：全服平均分与场均击杀
-- SELECT ROUND(AVG(total_score), 1) AS avg_score, ROUND(AVG(kills), 2) AS avg_kills
-- FROM match_record WHERE is_bot = 0;
