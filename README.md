# 《迷你竞技场》MiniArena

一个 **2D 俯视角、2~4 人实时联机**的竞技 Demo：**一局 3 分钟，满场抢金币、击杀抢走对方一半金币分、2 秒内连杀让击杀分翻倍，时间到出积分排行榜，第一名是冠军**。客户端 Unity，服务端 Java，**服务端权威**——所有移动、命中、伤害、计分与排名都由服务端算。

个人独立开发。

## 直接下载试玩（Windows，免安装、免装 JDK）

不想编译？到 **[Releases](https://github.com/caicai-gao/mini-arena/releases/latest)** 下这两个包：

| 包 | 大小 | 说明 |
| --- | --- | --- |
| `MiniArena-Server-v1.0.zip` | 38 MB | 服务端，自带精简 JRE 17，双击 `启动服务端.bat` 即可，**不需要装数据库** |
| `MiniArena-Client-v1.0.zip` | 28 MB | 客户端，双击 `MiniArena.exe` 即可 |

**下载试玩（Windows，免安装）**

两个包解压后：
1. 先双击服务端的 `启动服务端.bat`，看到 `游戏服务器已启动，监听端口 8888` 就别关
2. 再双击客户端的 `MiniArena.exe`，点「人机对战」直接开打，或「联机对战」两人打
3. 打完一局用浏览器打开 `http://127.0.0.1:8081/`，能看到刚才那一局的战绩明细（服务端自带的战绩页）

包里都带 `如何开始.txt` / `如何启动.txt`，键位、计分规则、双开联机步骤都写了。

![实机画面](screenshots/MainCamera_2026-12-30_17-11-27-051.png)

---

## 技术栈

| 层 | 选型 |
| --- | --- |
| 客户端 | Unity 2022.3.62f3c1 + C#（约 25 个脚本） |
| 服务端 | Java 17 + Netty 4.1 + Maven（18 个类） |
| 通信 | TCP 长连接，4 字节长度前缀解决粘包/半包 |
| 序列化 | Protobuf 3.25，`Packet.oneof` 收敛 26 种消息体 |
| 帧循环 | 20Hz 固定 tick（`GameTickLoop`） |
| 持久层 | SQLite（默认，单文件免安装）/ MySQL 8，JDBC + DAO 接口双实现，一局结束整局异步落库 |
| 架构 | 服务端权威，客户端只上报操作意图 |

## 核心设计

**协议层**
`PacketFrameDecoder` 按 4 字节大端长度切包，解决 TCP 粘包/半包；`game.proto` 用 `oneof` 把登录、建房、加入、移动、攻击、技能、金币、计分、排行榜等 26 种消息收在一个 `Packet` 里，客户端与服务端共用同一份 proto（两份文件 MD5 必须一致）。

**权威与同步**
客户端只发"我要往哪走 / 我要打谁"，服务端在 20Hz tick 里算移动、算命中、算伤害，再把状态快照广播回各客户端。改客户端内存数值不会影响战局。

**战斗系统**
四职业差异化（数值全部集中在 `ClassConfig`）：

| 职业 | HP | 移速 | 轻击 | 特色技能（K） |
| --- | --- | --- | --- | --- |
| 战士 | 120 | 6.0 | 30 | 旋风斩，半径 2.8 AOE 45 伤 |
| 刺客 | 80 | 7.2 | 22（背刺 ×1.6） | 影袭，闪现 3.5m 落地 35 伤 |
| 法师 | 90 | 5.6 | 20（射线 8m） | 冰环，半径 3.2、25 伤 + 减速 |
| 坦克 | 160 | 5.0 | 20 | 护盾，2 秒免疫；受伤 ×0.7 |

三处占点提供 Buff：移速 +40%、攻速 +30%（轻击 CD 400→300ms）、每秒回血 5。

**计分赛制（本轮新增的核心玩法）**

| 项 | 规则 | 实现要点 |
| --- | --- | --- |
| 单局时长 | 180 秒，第一个真人进房即开赛，倒计时归零结束 | `Room.phase` 0/1/2 状态机 + 200ms 一次 `MatchStateEvent` |
| 金币 | 6 个固定点，距 0.9m 自动拾取 +10，10 秒原地重生 | 服务端权威：`CoinSync` 只下发 `active`，客户端不判定拾取 |
| 击杀分 | 基础 20，2 秒内连杀倍数 1/2/4/8 | 服务端按 `lastKillMs` 判窗口，倍数只放大基础分 |
| 抢金币 | 击杀瞬间抢走对方**当前金币分的一半**（向下取整），被抢方同步扣 | 金币分与击杀分分账，抢来的分不进倍率 |
| 排行榜 | 总分降序 → 击杀多者优先 → 死亡少者优先，第一行标冠军 | `MatchResultEvent` 一次下发全部条目，客户端只排序不计算 |
| 结算定格 | 结束后定格 15 秒再自动开下一局 | 服务端整段跳过攻击/AI/金币刷新，只广播冻结快照；客户端再叠一层表现冻结 |

**房间与连接**
`RoomManager` / `SessionManager` 分层管理房间与连接；同一房间消息由 Netty EventLoop 串行处理，房间状态更新无需额外加锁；单房上限 4 人，支持断线清理与同账号重复登录拒绝（`code=2`）。

**Bot**
训练机作为服务端实体（ID 从 90001 起）接入同一 tick 与攻击判定流程，与真人共用一套状态机——所以人机对战和真人对战走的是同一份代码。

**战绩持久化**
一局结束时把排好序的计分条目整批写入 `match_record` 表：真人和训练机都记，一局 × 一名参与者一行，带名次、冠军标记与时长，便于回看人机混战的平均表现。

- 写入走单线程队列异步执行，20Hz tick 线程里不碰磁盘 IO，数据库再慢也不会拖慢对局结算；
- 存储层是 DAO 接口 + 两套实现：默认 SQLite（单文件 `data/mini_arena.db`，跟着包走、免安装），改 `db.properties` 一行即可切 MySQL 8，表结构见 `server/sql/schema_mysql.sql`；
- 配置成 MySQL 但连不上时自动退回 SQLite 并打日志，保证发布包在任何机器上双击就能跑；
- 附带一个只读查询接口（`jdk.httpserver`，零额外依赖）：`http://127.0.0.1:8081/` 看战绩列表，`/records?player=账号&limit=10` 取 JSON，`/health` 看后端与累计条数。它不改动游戏协议，客户端无需感知。

## 快速开始

**1. 启动服务端**

```bash
cd server
mvn clean compile
mvn dependency:copy-dependencies -DoutputDirectory=target/lib -DincludeScope=runtime
# 然后运行 com.game.server.GameServer（默认监听 8888）
```

或在 IDEA 里直接运行 `com.game.server.GameServer`。

**2. 启动客户端**

- Unity 打开本工程 → 打开 `Assets/Scenes/BattleDemo.unity` → Play；或
- 用已打包的 `MiniArena.exe`（构建产物，需自行用 `BuildWin.Build` 生成）

**3. 联机**

主菜单 →「联机对战」→ 服务器填 `127.0.0.1:8888`、账号填 `alice` → 「开始连接」→ 自动建房；
第二个客户端用**不同账号**（如 `bob`）连接，输入房主房间号点「加入」即可同房对战。

> 注意：两个客户端不能用同一个账号，服务端会以 `code=2` 拒绝后登录者。

## 目录结构

```
Assets/            Unity 客户端（Scripts 下分 Battle / Net / Room / UIMgr / Audio）
server/            Java 服务端（Netty + Protobuf）
  server/src/main/java/com/game/server/db/   持久层：DAO 接口 + SQLite / MySQL 两套实现 + 战绩查询
  server/sql/schema_mysql.sql                建库建表脚本（切 MySQL 时用）
  server/db.properties                       存储后端与端口配置
Protocol/          客户端侧 proto
server/src/main/proto/   服务端侧 proto（与上一份必须保持一致）
screenshots/       实机截图
```

> 对局数据默认落在服务端目录下的 `data/mini_arena.db`（SQLite 单文件）。想换 MySQL：先跑 `server/sql/schema_mysql.sql`，再把 `db.properties` 里的 `db.backend` 改成 `mysql` 并填账号密码。

## 文档

- [玩法说明](README_玩法说明.md)——安装启动、操作键位、3 分钟赛制、金币与连杀规则、职业数值、联机步骤、常见问题

## 实机画面

同一局内两名玩家对峙：血条、占点柱、技能范围全部由服务端下发的状态驱动，客户端只做表现。

| 双人对峙 | 技能范围与命中 |
| --- | --- |
| ![双人对峙](screenshots/MainCamera_2026-12-30_17-12-38-616.png) | ![技能范围](screenshots/MainCamera_2026-12-30_18-26-05-257.png) |

## 已知限制

- 未做客户端预测与回滚，高延迟下移动略有跟随感
- 仅验证 2 人联机，4 人同房的同步压力未做压测
- 战绩只存对局结果，不含逐帧回放；MySQL 与 SQLite 两套实现只保证表结构与查询行为一致，没做过跨库数据迁移
- 结算停手由客户端表现层冻结实现（协议中暂无 leave 消息）
- **单人局连杀仍偏难**：每房已生成 2 个训练机（90003/90004），但满血 bot 要连中 10 次才死（≈13 秒），`连杀=1x1` 仍是常态；连杀翻倍的真实收益在 2 人以上房间
- **训练机捡金币是次要行为**：优先追人，只在每次出手后的 2.5 秒后撤窗口里顺路捡 14 米内最近一枚金币（实测 `[金币] pid=9000x 拾取 +10`）

---

**作者**：caicai-gao（GitHub）
