# 《迷你竞技场》MiniArena

一个 **2D 俯视角、2~4 人实时联机**的竞技 Demo：抢金币、打对手、先到目标分数获胜。客户端 Unity，服务端 Java，**服务端权威**——所有移动、命中、伤害、胜负都由服务端计算。

个人独立开发，用于支撑游戏服务端 / Unity 客户端方向的展示。

![实机画面](screenshots/MainCamera_2026-12-30_17-11-27-051.png)

---

## 技术栈

| 层 | 选型 |
| --- | --- |
| 客户端 | Unity 2022.3.62f3c1 + C#（约 25 个脚本） |
| 服务端 | Java 17 + Netty 4.1 + Maven（18 个类） |
| 通信 | TCP 长连接，4 字节长度前缀解决粘包/半包 |
| 序列化 | Protobuf 3.25，`Packet.oneof` 收敛 21 种消息体 |
| 帧循环 | 20Hz 固定 tick（`GameTickLoop`） |
| 架构 | 服务端权威，客户端只上报操作意图 |

## 核心设计

**协议层**
`PacketFrameDecoder` 按 4 字节大端长度切包，解决 TCP 粘包/半包；`game.proto` 用 `oneof` 把登录、建房、加入、移动、攻击、技能、结算等 21 种消息收在一个 `Packet` 里，客户端与服务端共用同一份 proto（两份文件 MD5 必须一致）。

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

**房间与连接**
`RoomManager` / `SessionManager` 分层管理房间与连接；同一房间消息由 Netty EventLoop 串行处理，房间状态更新无需额外加锁；单房上限 4 人，支持断线清理与同账号重复登录拒绝（`code=2`）。

**Bot**
训练机作为服务端实体（ID 从 90001 起）接入同一 tick 与攻击判定流程，与真人共用一套状态机——所以人机对战和真人对战走的是同一份代码。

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
Protocol/          客户端侧 proto
server/src/main/proto/   服务端侧 proto（与上一份必须保持一致）
screenshots/       实机截图
```

## 文档

- [玩法说明](README_玩法说明.md)——键位、职业数值、联机步骤、胜负判定

## 实机画面

同一局内两名玩家对峙：血条、占点柱、技能范围全部由服务端下发的状态驱动，客户端只做表现。

| 双人对峙 | 技能范围与命中 |
| --- | --- |
| ![双人对峙](screenshots/MainCamera_2026-12-30_17-12-38-616.png) | ![技能范围](screenshots/MainCamera_2026-12-30_18-26-05-257.png) |

## 已知限制

- 未做客户端预测与回滚，高延迟下移动略有跟随感
- 仅验证 2 人联机，4 人同房的同步压力未做压测
- 服务端暂无持久层，对局数据不落库
- 结算停手由客户端表现层冻结实现（协议中暂无 leave 消息）

---

**作者**：caicai-gao（GitHub）
