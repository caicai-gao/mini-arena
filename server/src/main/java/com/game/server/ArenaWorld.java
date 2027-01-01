package com.game.server;

import com.game.protocol.GameProto;
import com.game.server.db.MatchRecordStore;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ConcurrentLinkedQueue;
import java.util.concurrent.atomic.AtomicLong;
import java.util.Queue;
import java.util.Random;

/**
 * 竞技场世界状态（单例，服务端权威）：集中管理所有玩家（含 AI 训练机）的运动、碰撞与战斗状态。
 *
 * 职责：
 *   1. 按 playerId 维护权威坐标、输入方向、战斗状态（HP / 存活 / 分数 / 冷却）；
 *   2. 20Hz tick 中结算移动 + 障碍碰撞 + 攻击判定 + 死亡自动复活 + AI 训练机行为；
 *   3. 按房间分组，只向本房间成员广播位置快照与战斗事件；
 *   4. 玩家断线时移除全部状态，避免残留“幽灵玩家”。
 *
 * 线程模型：
 *   - IO 线程只写 inputs / pendingAttacks（并发容器），不直接改权威状态；
 *   - 唯一 tick 线程消费队列、结算坐标与战斗、组装广播，无锁且无竞争。
 */
public final class ArenaWorld {
    public static final ArenaWorld INSTANCE = new ArenaWorld();

    // 与客户端约定的 20Hz 固定 tick 参数
    public static final int TICK_RATE = 20;                 // 每秒 tick 次数
    public static final float FIXED_DT = 1.0f / TICK_RATE;  // 固定步长（秒）
    public static final float MOVE_SPEED = 6.0f;            // 真人人移动速度（单位/秒）
    public static final float ARENA_HALF_SIZE = 20.0f;      // 竞技场半边长（坐标 ±20）
    public static final float PLAYER_RADIUS = 0.45f;        // 玩家碰撞圆半径（米）

    // 战斗参数（服务端权威）
    public static final float ATTACK_RANGE = 2.4f;                       // 攻击射程（米，与客户端挥砍弧半径一致）
    public static final float ATTACK_HALF_ANGLE = (float) Math.toRadians(75); // 前方 ±75° 扇形，与客户端指示器张角一致
    public static final float TARGET_RADIUS = PLAYER_RADIUS;             // 目标碰撞半径 0.45，视觉贴上即命中
    public static final long COOLDOWN_TOLERANCE_MS = 40L;               // 网络抖动容差：客户端按本地冷却发请求，服务端只拦明显超频
    public static final int ATTACK_DAMAGE = CombatState.ATTACK_DAMAGE;   // 轻击 25 血

    // 攻击分型参数（服务端权威）
    public static final int ATK_LIGHT = 1;                              // 轻击：25 伤 / 2.4m / ±75° / 400ms
    public static final int ATK_HEAVY = 2;                              // 重击：45 伤 / 2.6m / ±35° / 1200ms / 前摇 250ms
    public static final int ATK_DASH = 3;                               // 突进：15 伤 / 位移 3m / 2500ms
    public static final int HEAVY_DAMAGE = 45;
    public static final float HEAVY_RANGE = 2.6f;
    public static final float HEAVY_HALF_ANGLE = (float) Math.toRadians(35);
    public static final long HEAVY_COOLDOWN_MS = 1200L;
    public static final long HEAVY_WINDUP_MS = 250L;
    public static final int DASH_DAMAGE = 15;
    public static final float DASH_DISTANCE = 3.0f;
    public static final float DASH_HIT_RANGE = 1.8f;
    public static final float DASH_HALF_ANGLE = (float) Math.toRadians(90);
    public static final long DASH_COOLDOWN_MS = 2500L;

    // 通用技能：skill_id=1「裂地斩」圆形 AOE
    public static final int SKILL_RIFT = 1;
    public static final float SKILL_RIFT_RADIUS = 2.6f;
    public static final int SKILL_RIFT_DAMAGE = 40;
    public static final long SKILL_RIFT_COOLDOWN_MS = 6000L;

    public static final float SPEED_BUFF_MULT = 1.4f;                   // bit0 移速 +40%
    public static final float HASTE_COOLDOWN_MULT = 0.75f;              // bit1 攻速 +30%（400ms -> 300ms）
    public static final int REGEN_PER_SECOND = 5;                       // bit2 每秒回血 5

    // ---- 第 22 轮：抢金币 + 3 分钟计分赛参数（服务端权威） ----
    public static final long COIN_RESPAWN_MS = 10000L;                  // 金币拾取后 10 秒重生
    public static final int COIN_PICK_SCORE = 10;                       // 单枚金币分值
    public static final float COIN_PICK_RADIUS = 0.9f;                  // 拾取半径（米）
    public static final long RESULT_FREEZE_MS = 15000L;                 // 结算后定格 15 秒再开下一局
    public static final long MATCH_STATE_PUSH_INTERVAL_MS = 1000L;      // 倒计时推送间隔
    public static final long STREAK_WINDOW_MS = 2000L;                  // 连杀窗口 2 秒
    public static final int KILL_BASE_SCORE = 20;                       // 击杀基础分
    public static final String BOT_DISPLAY_NAME = "AI 训练机";          // 排行榜中 bot 的昵称
    public static final int BOTS_PER_ROOM = 2;                          // 每房自动补的训练机数量（单人局也能打出连杀）
    public static final float BOT_COIN_CHASE_RADIUS = 14f;              // bot 后撤去捡金币时，能追的最大距离（米）

    /**
     * 3 个占点能量柱（与客户端 Assets/Scripts/Battle/ArenaCaptureZones.cs 位置一致）：
     *   0=(-12,0) 移速+40%，1=(12,0) 攻速+30%，2=(0,-12) 每秒回血5
     */
    public static final CaptureZone[] ZONES = {
        new CaptureZone(0, -12f, 0f, BuffState.BUFF_SPEED, 0.4f),
        new CaptureZone(1,  12f, 0f, BuffState.BUFF_HASTE, 0.3f),
        new CaptureZone(2,  0f, -12f, BuffState.BUFF_REGEN, 5f),
    };

    // AI 训练机 ID 生成器（90001 起）与随机重生器
    private final AtomicLong botIdGenerator = new AtomicLong(Bot.BOT_ID_START - 1);
    private final Random random = new Random();

    /**
     * 静态障碍矩形（中心点 centerX/centerY + 宽 width/高 height，单位米）。
     * 客户端 Assets/Scripts/Battle/ArenaObstacles.cs 必须与此完全一致，
     * 否则客户端看到的障碍与服务端权威碰撞不对齐。
     */
    public static final Obstacle[] OBSTACLES = {
        new Obstacle( 0f,  0f, 4f, 2f, "crate"),
        new Obstacle(-8f,  6f, 2f, 2f, "rock"),
        new Obstacle( 8f, -6f, 2f, 2f, "rock"),
        new Obstacle( 6f,  8f, 2f, 4f, "crate"),
        new Obstacle(-6f, -8f, 2f, 4f, "rock"),
    };

    /** 障碍矩形描述：中心点 + 宽高 + 美术类型（rock / crate） */
    public static final class Obstacle {
        public final float centerX;
        public final float centerY;
        public final float width;
        public final float height;
        public final String type;

        public Obstacle(float centerX, float centerY, float width, float height, String type) {
            this.centerX = centerX;
            this.centerY = centerY;
            this.width = width;
            this.height = height;
            this.type = type;
        }
    }

    /** 一次待处理攻击（IO 线程入队，tick 线程消费） */
    private static final class AttackInput {
        final long attackerId;
        final float facing;
        final int attackType;
        AttackInput(long attackerId, float facing, int attackType) {
            this.attackerId = attackerId;
            this.facing = facing;
            this.attackType = attackType;
        }
    }

    /** 一次待处理技能 */
    private static final class SkillInput {
        final long casterId;
        final int skillId;
        final float facing;
        SkillInput(long casterId, int skillId, float facing) {
            this.casterId = casterId;
            this.skillId = skillId;
            this.facing = facing;
        }
    }

    /** 重击前摇：延迟 HEAVY_WINDUP_MS 后结算，判定朝向取发起时刻 */
    private static final class PendingHeavy {
        final long attackerId;
        final float facingAtStart;
        final long executeAtMs;
        PendingHeavy(long attackerId, float facingAtStart, long executeAtMs) {
            this.attackerId = attackerId;
            this.facingAtStart = facingAtStart;
            this.executeAtMs = executeAtMs;
        }
    }

    // 权威坐标 [x, y, facing]：仅 tick 线程读写
    private final Map<Long, float[]> positions = new ConcurrentHashMap<>();
    // 最新输入方向 [moveX, moveY]：IO 线程写、tick 线程读
    private final Map<Long, int[]> inputs = new ConcurrentHashMap<>();
    // 战斗状态：仅 tick 线程读写
    private final Map<Long, CombatState> combatStates = new ConcurrentHashMap<>();
    // 待处理攻击 / 技能 / 职业选择队列：IO 线程写、tick 线程消费
    private final Queue<AttackInput> pendingAttacks = new ConcurrentLinkedQueue<>();
    private final Queue<SkillInput> pendingSkills = new ConcurrentLinkedQueue<>();
    private final Queue<long[]> pendingClassSelects = new ConcurrentLinkedQueue<>(); // [playerId, classId]
    private final List<PendingHeavy> pendingHeavies = new ArrayList<>();
    // 第 22 轮：已单独发过 CoinSync 的玩家 -> 所在房间号，用于进房时补发一次金币全量
    private final Map<Long, String> coinSyncSentRoom = new ConcurrentHashMap<>();

    private ArenaWorld() { }

    public static ArenaWorld getInstance() { return INSTANCE; }

    /** 房间创建后自动补 AI 训练机（仅 tick 线程调用）。补到 BOTS_PER_ROOM 个：单人局也能连杀 */
    public void spawnBot(Room room) {
        if (room == null) return;
        while (room.bots().size() < BOTS_PER_ROOM) {
            long botId = botIdGenerator.incrementAndGet();
            Bot bot = new Bot(botId, room.getRoomId());
            room.addBot(bot);
            positions.put(botId, botSpawnState(botId));
            combatState(botId); // 初始化满血存活、score=0 的战斗状态
            System.out.println("[训练机] 房间 " + room.getRoomId() + " 生成 bot playerId=" + botId
                    + "（本房第 " + room.bots().size() + " 个）");
        }
    }

    /** 收到 MoveInputReq：保存方向；死亡玩家的输入直接忽略 */
    public void onMoveInput(long playerId, int moveX, int moveY) {
        if (playerId <= 0) return;
        CombatState cs = combatStates.get(playerId);
        if (cs != null && !cs.alive) return; // 死亡期间不参与移动
        inputs.put(playerId, new int[] { clampDir(moveX), clampDir(moveY) });
    }

    /** 收到 AttackReq：入队，由 tick 线程权威裁决命中与扣血 */
    public void onAttack(long playerId, float facing, int attackType) {
        if (playerId <= 0) return;
        if (attackType != ATK_LIGHT && attackType != ATK_HEAVY && attackType != ATK_DASH) attackType = ATK_LIGHT;
        pendingAttacks.add(new AttackInput(playerId, facing, attackType));
    }

    /** 收到 SkillReq：入队，由 tick 线程权威裁决 */
    public void onSkill(long playerId, int skillId, float facing) {
        if (playerId <= 0) return;
        pendingSkills.add(new SkillInput(playerId, skillId, facing));
    }

    /** 收到 ClassSelectReq：入队，由 tick 线程切换职业并同步最大生命 */
    public void onClassSelect(long playerId, int classId) {
        if (playerId <= 0) return;
        if (classId < ClassConfig.CLASS_WARRIOR || classId > ClassConfig.CLASS_TANK) classId = ClassConfig.CLASS_WARRIOR;
        pendingClassSelects.add(new long[] { playerId, classId });
    }

    /** 玩家断线：清除其位置、输入、战斗状态与未处理攻击 */
    public void removePlayer(long playerId) {
        if (playerId <= 0) return;
        positions.remove(playerId);
        inputs.remove(playerId);
        combatStates.remove(playerId);
        pendingAttacks.removeIf(a -> a.attackerId == playerId);
        pendingSkills.removeIf(s -> s.casterId == playerId);
        pendingClassSelects.removeIf(c -> c[0] == playerId);
        pendingHeavies.removeIf(h -> h.attackerId == playerId);
        coinSyncSentRoom.remove(playerId); // 第 22 轮：下次进房时重新发一次 CoinSync
    }

    /** 取（必要时创建）玩家战斗状态；仅 tick 线程调用 */
    private CombatState combatState(long playerId) {
        return combatStates.computeIfAbsent(playerId, k -> new CombatState());
    }

    /**
     * 执行一次权威 tick：按房间分组结算移动、攻击、AI、复活，并广播位置快照。
     * 仅在 GameTickLoop 的单一 tick 线程中调用。
     */
    public void tick() {
        long nowMs = System.currentTimeMillis();
        Set<Long> alivePlayerIds = new HashSet<>();

        // 0. 一次性取出本轮全部攻击与技能请求（IO 线程已入队）
        List<AttackInput> attacks = new ArrayList<>();
        AttackInput a;
        while ((a = pendingAttacks.poll()) != null) attacks.add(a);
        List<SkillInput> skills = new ArrayList<>();
        SkillInput sk;
        while ((sk = pendingSkills.poll()) != null) skills.add(sk);
        List<long[]> classSelects = new ArrayList<>();
        long[] csSel;
        while ((csSel = pendingClassSelects.poll()) != null) classSelects.add(csSel);

        // 1. 按房间分组：每个房间单独结算、单独广播，互不串号
        for (Room room : RoomManager.getInstance().getRooms()) {
            List<Session> members = new ArrayList<>();
            for (Session session : room.getMembers().values()) {
                if (session.getChannel().isActive()) {
                    members.add(session);
                }
            }
            List<Bot> bots = room.bots();
            if (members.isEmpty() && bots.isEmpty()) continue;

            // 本房间全部权威参战者 ID（真人 + bot）
            List<Long> participantIds = new ArrayList<>();
            for (Session session : members) participantIds.add(session.getPlayerId());
            for (Bot b : bots) participantIds.add(b.playerId);

            // ---- 第 22 轮：比赛生命周期（房间有真人且 phase!=1 时开新局；无真人 phase 归 0） ----
            if (members.isEmpty()) {
                room.phase = 0;
            } else if (room.phase != 1) {
                // 结算冻结 15 秒后才自动开下一局；首次开赛（phase=0）立即开
                if (room.phase == 0 || (room.phase == 2 && nowMs - room.lastResultMs >= RESULT_FREEZE_MS)) {
                    startRound(room, nowMs, participantIds);
                    pushMatchState(room, nowMs, true); // 阶段切换立刻补发
                }
            }
            // 时间到：结束本局、立即广播结算排行榜
            if (room.phase == 1 && nowMs >= room.matchEndMs) {
                endRound(room, nowMs, members, bots);
                pushMatchState(room, nowMs, true); // 阶段切换立刻补发
            }

            // 第 22 轮：结算后 15 秒冻结展示期——跳过移动/攻击/技能/占点/buff/bot AI/金币刷新，
            // 只广播冻结的 PlayerPositionBroadcast（保证画面定格、人机不再攻击）
            boolean frozen = room.phase == 2 && (nowMs - room.lastResultMs) < RESULT_FREEZE_MS;
            if (!frozen) {
                // 2. 处理自动复活（真人 2.5s 回出生点，bot 3s 随机位置）
                processRespawns(nowMs, room, participantIds);

                // 2.5 统一递减 buff、按回血 buff 每秒 +5 HP（20Hz tick，dt=50ms）
                long dtMs = (long) (FIXED_DT * 1000L);
                for (long pid : participantIds) {
                    CombatState cs = combatState(pid);
                    cs.tickBuffs(dtMs);
                    if (cs.alive && cs.hasBuff(BuffState.BUFF_REGEN)) {
                        // 用浮点余量累加：5/s * 0.05s = 0.25/tick，攒满 1 点才加血，杜绝四舍五入归零
                        cs.regenRemainder += REGEN_PER_SECOND * FIXED_DT;
                        int heal = (int) cs.regenRemainder;
                        if (heal > 0) {
                            cs.regenRemainder -= heal;
                            cs.hp = Math.min(cs.maxHp, cs.hp + heal);
                        }
                    } else {
                        cs.regenRemainder = 0f;
                    }
                }

                // 2.6 占点能量柱：累计站圈秒数，满 2 秒广播 ZoneClaimEvent 并授予 buff 15 秒
                processCaptureZones(room, participantIds);

                // 3. 处理本房间成员（真人）的攻击请求
                for (AttackInput attack : attacks) {
                    if (room.contains(attack.attackerId)) {
                        processAttack(nowMs, attack, room, participantIds);
                    }
                }

                // 3.5 处理到期的重击前摇（判定朝向取发起时刻）
                resolvePendingHeavies(nowMs, room, participantIds);

                // 3.6 处理本房间成员的技能请求
                for (SkillInput skill : skills) {
                    if (room.contains(skill.casterId)) {
                        processSkill(nowMs, skill, room, participantIds);
                    }
                }

                // 3.7 处理职业选择：切换职业、同步 maxHp、广播 ClassSelectEvent
                for (long[] sel : classSelects) {
                    if (room.contains(sel[0])) {
                        applyClassSelect(room, sel[0], (int) sel[1]);
                    }
                }

                // 4. AI 训练机行为：朝最近存活真人移动 + 近身攻击（一房可多个，逐个跑）
                for (Bot b : bots) {
                    stepBot(nowMs, room, b, participantIds);
                }

                // 4.5 第 22 轮：金币拾取与冷却重生
                processCoins(nowMs, room, participantIds);

                // 4.6 第 22 轮：每 1000ms 推送一次本局倒计时
                pushMatchState(room, nowMs, false);
            }

            // 5. 结算位置并组装带战斗状态的全量快照（冻结期直接用当前位置，不推进一步）
            GameProto.PlayerPositionBroadcast.Builder broadcast =
                    GameProto.PlayerPositionBroadcast.newBuilder()
                            .setServerTime(nowMs);

            for (long playerId : participantIds) {
                alivePlayerIds.add(playerId);
                float[] state = frozen ? positions.get(playerId) : null;
                if (state == null) state = stepPlayer(playerId, isBot(room, playerId));
                CombatState cs = combatState(playerId);
                broadcast.addStates(buildPlayerState(playerId, state, cs, nowMs));
            }

            // 6. 只把本房间快照发给本房间真人客户端（bot 无连接）
            GameProto.Packet packet = GameProto.Packet.newBuilder()
                    .setPlayerPositionBroadcast(broadcast.build())
                    .build();
            for (Session session : members) {
                SessionManager.getInstance().send(session.getChannel(), packet);
            }

            // 6.5 第 22 轮：进房时给新玩家单独补发一次 CoinSync 全量
            for (Session session : members) {
                long pid = session.getPlayerId();
                if (!room.getRoomId().equals(coinSyncSentRoom.get(pid))) {
                    SessionManager.getInstance().send(session.getChannel(),
                            GameProto.Packet.newBuilder().setCoinSync(buildCoinSync(room)).build());
                    coinSyncSentRoom.put(pid, room.getRoomId());
                }
            }
        }

        // 7. 兜底清理：不在任何房间里的残留状态直接丢弃
        positions.keySet().retainAll(alivePlayerIds);
        inputs.keySet().retainAll(alivePlayerIds);
        combatStates.keySet().retainAll(alivePlayerIds);
    }

    // ---- 第 22 轮：比赛生命周期、金币、排行榜与 PlayerState 组装 ----

    /** 开新一局：局号+1、3 分钟倒计时、所有参战者重置计分与状态、6 个金币全刷出 */
    private void startRound(Room room, long nowMs, List<Long> participantIds) {
        room.startRound(nowMs);
        for (long pid : participantIds) {
            combatState(pid).resetForNewRound();
            inputs.put(pid, new int[] { 0, 0 });
        }
        for (Bot b : room.bots()) b.windupStartMs = -1L;
        pendingHeavies.removeIf(h -> participantIds.contains(h.attackerId));
        broadcastToRoom(room, GameProto.Packet.newBuilder().setCoinSync(buildCoinSync(room)).build());
        System.out.println("[比赛] 房间 " + room.getRoomId() + " 第 " + room.roundIndex
                + " 局开始，180 秒，6 金币刷新");
    }

    /** 结束本局：phase=2、记录结算时刻、立即广播按总积分排序的 MatchResultEvent */
    private void endRound(Room room, long nowMs, List<Session> members, List<Bot> bots) {
        room.endRound(nowMs);
        List<GameProto.ScoreEntry> entries = new ArrayList<>();
        for (Session s : members) {
            long pid = s.getPlayerId();
            CombatState cs = combatState(pid);
            String name = (s.getAccount() == null || s.getAccount().trim().isEmpty())
                    ? ("玩家" + pid) : s.getAccount();
            entries.add(buildScoreEntry(pid, name, cs, false));
        }
        int bi = 1;
        for (Bot b : bots) {
            String botName = bots.size() > 1 ? (BOT_DISPLAY_NAME + " " + bi) : BOT_DISPLAY_NAME;
            entries.add(buildScoreEntry(b.playerId, botName, combatState(b.playerId), true));
            bi++;
        }
        // 排序：total_score 降序，同分 kills 降序，再 deaths 升序
        Collections.sort(entries, new Comparator<GameProto.ScoreEntry>() {
            @Override
            public int compare(GameProto.ScoreEntry a, GameProto.ScoreEntry b) {
                if (a.getTotalScore() != b.getTotalScore()) return Integer.compare(b.getTotalScore(), a.getTotalScore());
                if (a.getKills() != b.getKills()) return Integer.compare(b.getKills(), a.getKills());
                return Integer.compare(a.getDeaths(), b.getDeaths());
            }
        });
        // 全 0 分时 champion_id=0 且无人标记冠军；否则第一名 is_champion=true
        long championId = 0L;
        if (!entries.isEmpty() && entries.get(0).getTotalScore() > 0) {
            championId = entries.get(0).getPlayerId();
            GameProto.ScoreEntry first = entries.get(0);
            entries.set(0, first.toBuilder().setIsChampion(true).build());
        }
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setMatchResultEvent(GameProto.MatchResultEvent.newBuilder()
                        .addAllEntries(entries)
                        .setChampionId(championId)
                        .setRoundIndex(room.roundIndex))
                .build());
        // 本局结束即落库：entries 已经排好序、冠军也标过了，直接交给持久层异步写入，
        // 队列化后不占 tick 时间（数据库再慢也只影响入库时机，不影响对局结算）
        MatchRecordStore.getInstance().recordAsync(
                room.getRoomId(),
                room.roundIndex,
                room.matchEndMs - Room.MATCH_DURATION_MS,
                nowMs,
                entries,
                championId);
        System.out.println("[比赛] 房间 " + room.getRoomId() + " 第 " + room.roundIndex
                + " 局结束，champion=" + championId + " 定格 15 秒");
    }

    private static GameProto.ScoreEntry buildScoreEntry(long pid, String name, CombatState cs, boolean isBot) {
        return GameProto.ScoreEntry.newBuilder()
                .setPlayerId(pid)
                .setPlayerName(name)
                .setTotalScore(cs.totalScore())
                .setCoinScore(cs.coinScore)
                .setKillScore(cs.killScore)
                .setKills(cs.kills)
                .setDeaths(cs.deaths)
                .setClassId(cs.classId)
                .setIsBot(isBot)
                .build();
    }

    /** 每 1000ms 广播一次 MatchStateEvent，force=true 时阶段切换立刻补发 */
    private void pushMatchState(Room room, long nowMs, boolean force) {
        if (!force && (nowMs - room.lastStatePushMs) < MATCH_STATE_PUSH_INTERVAL_MS) return;
        room.lastStatePushMs = nowMs;
        int remainMs = (int) Math.max(0L, room.matchEndMs - nowMs);
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setMatchStateEvent(GameProto.MatchStateEvent.newBuilder()
                        .setPhase(room.phase)
                        .setRemainMs(remainMs)
                        .setRoundIndex(room.roundIndex))
                .build());
    }

    /** 构建金币全量同步（respawn_ms=10000、pick_score=10） */
    private static GameProto.CoinSync buildCoinSync(Room room) {
        GameProto.CoinSync.Builder b = GameProto.CoinSync.newBuilder()
                .setRespawnMs((int) COIN_RESPAWN_MS)
                .setPickScore(COIN_PICK_SCORE);
        for (Room.CoinSpot c : room.coins()) {
            b.addCoins(GameProto.Coin.newBuilder()
                    .setCoinId(c.coinId)
                    .setPosX(c.x)
                    .setPosY(c.y)
                    .setActive(c.active));
        }
        return b.build();
    }

    /** 金币拾取（<=0.9 米自动拾取 +10 金币分）与冷却到期重生（广播 CoinSync 全量） */
    private void processCoins(long nowMs, Room room, List<Long> participantIds) {
        List<Room.CoinSpot> coins = room.coins();
        boolean respawned = false;
        for (Room.CoinSpot c : coins) {
            if (!c.active && nowMs >= c.respawnAtMs) {
                c.active = true;
                respawned = true;
            }
        }
        boolean picked = false;
        for (long pid : participantIds) {
            CombatState cs = combatState(pid);
            if (!cs.alive) continue;
            float[] p = positions.get(pid);
            if (p == null) continue;
            for (Room.CoinSpot c : coins) {
                if (!c.active) continue;
                float dx = p[0] - c.x, dy = p[1] - c.y;
                if (dx * dx + dy * dy <= COIN_PICK_RADIUS * COIN_PICK_RADIUS) {
                    c.active = false;
                    c.respawnAtMs = nowMs + COIN_RESPAWN_MS;
                    cs.addCoinScore(COIN_PICK_SCORE);
                    broadcastToRoom(room, GameProto.Packet.newBuilder()
                            .setCoinPickEvent(GameProto.CoinPickEvent.newBuilder()
                                    .setCoinId(c.coinId)
                                    .setPlayerId(pid)
                                    .setGainScore(COIN_PICK_SCORE)
                                    .setPosX(c.x)
                                    .setPosY(c.y)
                                    .setTotalScore(cs.totalScore()))
                            .build());
                    picked = true;
                    System.out.println("[金币] pid=" + pid + " 拾取 coin=" + c.coinId
                            + " +" + COIN_PICK_SCORE + " 总分=" + cs.totalScore());
                }
            }
        }
        // 冷却到期 active=true 后（或拾取后）广播一次 CoinSync 全量
        if (respawned || picked) {
            broadcastToRoom(room, GameProto.Packet.newBuilder().setCoinSync(buildCoinSync(room)).build());
        }
    }

    /** 组装 PlayerState：补 total_score/coin_score/kill_score/kills/deaths/streak，score 继续填 kills */
    private static GameProto.PlayerState buildPlayerState(long playerId, float[] state, CombatState cs, long nowMs) {
        return GameProto.PlayerState.newBuilder()
                .setPlayerId(playerId)
                .setPosX(state[0])
                .setPosY(state[1])
                .setFacing(state[2])
                .setHp(cs.hp)
                .setMaxHp(cs.maxHp)
                .setAlive(cs.alive)
                .setScore(cs.kills)
                .setBuffFlags(cs.buffFlags(nowMs))
                .setClassId(cs.classId)
                .setTotalScore(cs.totalScore())
                .setCoinScore(cs.coinScore)
                .setKillScore(cs.killScore)
                .setKills(cs.kills)
                .setDeaths(cs.deaths)
                .setStreak(cs.streak)
                .build();
    }

    /** 判断某 playerId 是否是房间里的 bot */
    private static boolean isBot(Room room, long playerId) {
        for (Bot b : room.bots()) {
            if (b.playerId == playerId) return true;
        }
        return false;
    }

    /** AI 训练机：朝最近存活真人移动（速度 4.0，走碰撞），距离 <=1.8 每 1.3 秒造成 10 伤害，出招前 0.35 秒前摇 */
    private void stepBot(long nowMs, Room room, Bot bot, List<Long> participantIds) {
        CombatState cs = combatState(bot.playerId);
        if (!cs.alive) {
            bot.windupStartMs = -1L;
            return; // 死亡期间不移动不攻击
        }

        float[] bp = positions.computeIfAbsent(bot.playerId, ArenaWorld::botSpawnState);

        // 前摇到期：先播了 0.35 秒挥砍前摇，再结算伤害
        if (bot.windupStartMs >= 0L) {
            inputs.put(bot.playerId, new int[] { 0, 0 }); // 前摇期间站定
            if (nowMs - bot.windupStartMs >= Bot.WINDUP_MS) {
                long target = bot.windupTargetId;
                bot.windupStartMs = -1L;
                bot.windupTargetId = -1L;
                bot.lastAttackMs = nowMs;
                CombatState ts = combatState(target);
                if (ts != null && ts.alive) {
                    applyDamage(nowMs, room, participantIds, bot.playerId, target, Bot.ATTACK_DAMAGE);
                }
                bot.retreatUntilMs = nowMs + Bot.RETREAT_MS; // 打完一轮先撤：去捡金币或拉开距离
            }
            return;
        }

        // 找最近的存活真人玩家
        long targetId = -1L;
        float bestDist = Float.MAX_VALUE;
        for (long pid : participantIds) {
            if (pid == bot.playerId || pid >= Bot.BOT_ID_START) continue; // 只打真人
            CombatState ts = combatState(pid);
            if (!ts.alive) continue;
            float[] tp = positions.get(pid);
            if (tp == null) continue;
            float d = (float) Math.sqrt((tp[0] - bp[0]) * (tp[0] - bp[0])
                                     + (tp[1] - bp[1]) * (tp[1] - bp[1]));
            if (d < bestDist) {
                bestDist = d;
                targetId = pid;
            }
        }
        if (targetId < 0) {
            inputs.put(bot.playerId, new int[] { 0, 0 });
            return;
        }

        // 后撤期（hit-and-run）：优先跑向最近刷出的金币，把金币变成自己的分；
        // 附近没金币就朝远离玩家方向拉开。作用：① bot 也有金币分可被抢 ② 两个 bot 不会一起贴身把玩家按住打
        if (nowMs < bot.retreatUntilMs) {
            float[] dest = pickBotCoinTarget(room, bot, bp);
            if (dest == null && targetId >= 0) {
                float[] tp0 = positions.get(targetId);
                if (tp0 != null) dest = new float[] { bp[0] * 2f - tp0[0], bp[1] * 2f - tp0[1] };
            }
            if (dest != null) {
                float rdx = dest[0] - bp[0];
                float rdy = dest[1] - bp[1];
                float rdist = (float) Math.sqrt(rdx * rdx + rdy * rdy);
                bp[2] = (float) Math.atan2(rdy, rdx);
                if (rdist > 0.4f) {
                    int rmx = Math.abs(rdx) > 0.15f ? (rdx > 0 ? 1 : -1) : 0;
                    int rmy = Math.abs(rdy) > 0.15f ? (rdy > 0 ? 1 : -1) : 0;
                    inputs.put(bot.playerId, new int[] { rmx, rmy });
                } else {
                    inputs.put(bot.playerId, new int[] { 0, 0 });
                }
            } else {
                inputs.put(bot.playerId, new int[] { 0, 0 });
            }
            return;
        }

        float[] tp = positions.get(targetId);
        float dx = tp[0] - bp[0];
        float dy = tp[1] - bp[1];
        float dist = (float) Math.sqrt(dx * dx + dy * dy);
        bp[2] = (float) Math.atan2(dy, dx); // 朝向目标

        if (dist > Bot.ATTACK_RANGE) {
            // 朝目标方向移动（用 4.0 速度在 stepPlayer 中结算）
            int mx = Math.abs(dx) > 0.15f ? (dx > 0 ? 1 : -1) : 0;
            int my = Math.abs(dy) > 0.15f ? (dy > 0 ? 1 : -1) : 0;
            inputs.put(bot.playerId, new int[] { mx, my });
        } else {
            inputs.put(bot.playerId, new int[] { 0, 0 });
        }

        // 距离 <=1.8 且冷却 1.3 秒到：进入 0.35 秒前摇，广播挥砍前摇表现（hit_count=-4），到期再结算伤害
        if (dist <= Bot.ATTACK_RANGE && nowMs - bot.lastAttackMs >= Bot.ATTACK_INTERVAL_MS) {
            bot.windupStartMs = nowMs;
            bot.windupTargetId = targetId;
            broadcastBotWindup(room, bot.playerId, bp[0], bp[1], bp[2]);
        }
    }

    /** 给 bot 挑一个金币点：按 botId 错开起点避免两个 bot 抢同一枚，只挑当前刷出且在追逐半径内的最近一枚 */
    private static float[] pickBotCoinTarget(Room room, Bot bot, float[] bp) {
        List<Room.CoinSpot> coinList = room.coins();
        int n = coinList.size();
        if (n == 0) return null;
        int start = (int) Math.floorMod(bot.playerId, (long) n);
        float[] best = null;
        float bestD = Float.MAX_VALUE;
        for (int i = 0; i < n; i++) {
            Room.CoinSpot c = coinList.get((start + i) % n);
            if (!c.active) continue;
            float d = (float) Math.sqrt((c.x - bp[0]) * (c.x - bp[0]) + (c.y - bp[1]) * (c.y - bp[1]));
            if (d <= BOT_COIN_CHASE_RADIUS && d < bestD) {
                bestD = d;
                best = new float[] { c.x, c.y };
            }
        }
        return best;
    }

    /** 广播训练机挥砍前摇（复用 SkillEvent：hit_count=-4 表示前摇，x/y=bot 坐标，radius=持续秒数） */
    private static void broadcastBotWindup(Room room, long botId, float x, float y, float facing) {
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setSkillEvent(GameProto.SkillEvent.newBuilder()
                        .setCasterId((int) botId)
                        .setSkillId(4)
                        .setX(x).setY(y)
                        .setRadius(Bot.WINDUP_MS / 1000f)
                        .setDamage((int) Math.round(facing * 100))
                        .setHitCount(-4))
                .build());
    }

    /** 职业选择：切换职业、同步 maxHp（回满血）、广播 ClassSelectEvent 给全房间 */
    private void applyClassSelect(Room room, long playerId, int classId) {
        ClassConfig.Spec spec = ClassConfig.of(classId);
        CombatState cs = combatState(playerId);
        cs.classId = spec.classId;
        cs.maxHp = spec.maxHp;
        cs.hp = spec.maxHp;
        cs.alive = true;
        cs.pendingRespawn = false;
        cs.respawnAtMs = -1L;
        cs.shieldUntilMs = -1L;
        cs.slowUntilMs = -1L;
        cs.slowMult = 1.0f;
        // 切换职业时同步清空冷却，与客户端保持一致
        cs.lastSkillMs = -100000L;
        for (int i = 1; i < cs.lastAttackByType.length; i++) cs.lastAttackByType[i] = -100000L;
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setClassSelectEvent(GameProto.ClassSelectEvent.newBuilder()
                        .setPlayerId((int) playerId)
                        .setClassId(spec.classId)
                        .setMaxHp(spec.maxHp))
                .build());
        System.out.println("[职业] pid=" + playerId + " 选择 " + spec.name + " maxHp=" + spec.maxHp);
    }

    /** 从射线（origin, dir, maxDist）上找命中的最近存活敌人，返回 [targetId, hitDist]；无命中返回 null */
    private long[] raycastNearest(float ox, float oy, float dirX, float dirY, float maxDist,
                                  long attackerId, List<Long> participantIds) {
        long bestId = -1L;
        float bestDist = Float.MAX_VALUE;
        for (long tid : participantIds) {
            if (tid <= 0 || tid == attackerId) continue;
            if (!combatState(tid).alive) continue;
            float[] tp = positions.get(tid);
            if (tp == null) continue;
            float dx = tp[0] - ox, dy = tp[1] - oy;
            float proj = dx * dirX + dy * dirY;           // 沿射线投影
            if (proj < 0f || proj - TARGET_RADIUS > maxDist) continue;
            float perp = Math.abs(dx * (-dirY) + dy * dirX); // 垂直距离
            if (perp > TARGET_RADIUS) continue;
            if (proj < bestDist) { bestDist = proj; bestId = tid; }
        }
        return bestId < 0 ? null : new long[] { bestId, Float.floatToRawIntBits(bestDist) };
    }

    /** 判断 target 是否背对 attacker（target 朝向与 attacker->target 反方向夹角 > 120°） */
    private boolean isBackstab(long attackerId, long targetId) {
        float[] ap = positions.get(attackerId);
        float[] tp = positions.get(targetId);
        if (ap == null || tp == null) return false;
        // 从目标指向攻击者的方向
        float toAtkX = ap[0] - tp[0], toAtkY = ap[1] - tp[1];
        float len = (float) Math.sqrt(toAtkX * toAtkX + toAtkY * toAtkY);
        if (len < 1e-4f) return false;
        float angle = Math.abs(normalizeAngle((float) Math.atan2(toAtkY, toAtkX) - tp[2]));
        return angle > (float) Math.toRadians(120);
    }

    /** 冷却未到时只给本人回一条 CooldownEvent，不静默丢弃 */
    private static void sendCooldown(Room room, long playerId, int attackType, long remainMs) {
        Session s = room.getMembers().get(playerId);
        if (s != null && s.getChannel().isActive()) {
            SessionManager.getInstance().send(s.getChannel(), GameProto.Packet.newBuilder()
                    .setCooldownEvent(GameProto.CooldownEvent.newBuilder()
                            .setPlayerId((int) playerId)
                            .setAttackType(attackType)
                            .setRemainMs((int) Math.max(0L, remainMs)))
                    .build());
        }
    }

    /** 取某攻击分型的冷却时长（由职业配置表决定，轻击受攻速 buff 影响） */
    private long cooldownOf(CombatState atk, int attackType) {
        ClassConfig.Spec spec = ClassConfig.of(atk.classId);
        long cd;
        switch (attackType) {
            case ATK_HEAVY: cd = spec.heavyCooldownMs; break;
            case ATK_DASH: cd = spec.dashCooldownMs; break;
            default: cd = spec.lightCooldownMs; break;
        }
        return attackType == ATK_LIGHT && atk.hasBuff(BuffState.BUFF_HASTE)
                ? Math.round(cd * HASTE_COOLDOWN_MULT) : cd;
    }

    /** 扇形内找距离最近的存活敌人（dist - 目标半径 <= range，|角差| <= halfAngle） */
    private long findNearestInCone(float[] ap, float facing, float range, float halfAngle,
                                   long attackerId, List<Long> participantIds) {
        long targetId = -1L;
        float bestDist = Float.MAX_VALUE;
        for (long tid : participantIds) {
            if (tid <= 0 || tid == attackerId) continue;
            if (!combatState(tid).alive) continue;
            float[] tp = positions.get(tid);
            if (tp == null) continue;
            float dx = tp[0] - ap[0], dy = tp[1] - ap[1];
            float dist = (float) Math.sqrt(dx * dx + dy * dy);
            if (dist - TARGET_RADIUS > range || dist < 1e-4f) continue;
            float angleDiff = Math.abs(normalizeAngle((float) Math.atan2(dy, dx) - facing));
            if (angleDiff > halfAngle) continue;
            if (dist < bestDist) { bestDist = dist; targetId = tid; }
        }
        return targetId;
    }

    /**
     * 真人攻击分型判定（全部数值来自职业配置表 ClassConfig.Spec）：
     *   1=轻击（法师为远程射线，刺客背后×1.6）  2=重击（前摇，法师冰锥减速）
     *   3=突进/后跃（法师不造成伤害）  冷却未到回 CooldownEvent 给本人。
     */
    private void processAttack(long nowMs, AttackInput attack, Room room, List<Long> participantIds) {
        long attackerId = attack.attackerId;
        CombatState atk = combatState(attackerId);
        if (!atk.alive) return;
        ClassConfig.Spec spec = ClassConfig.of(atk.classId);

        int type = attack.attackType;
        long cooldown = cooldownOf(atk, type);
        long elapsed = nowMs - atk.lastAttackByType[type];
        if (elapsed < cooldown - COOLDOWN_TOLERANCE_MS) {
            sendCooldown(room, attackerId, type, cooldown - elapsed);
            return;
        }
        atk.lastAttackByType[type] = nowMs;
        atk.lastAttackMs = nowMs;

        float[] ap = positions.computeIfAbsent(attackerId, ArenaWorld::spawnState);
        if (type == ATK_HEAVY) {
            // 重击：记录发起时刻朝向，按职业前摇延迟结算
            pendingHeavies.add(new PendingHeavy(attackerId, attack.facing, nowMs + spec.heavyWindupMs));
            System.out.println("[战斗] 重击前摇 attacker=" + attackerId + " facing=" + attack.facing);
            return;
        }
        if (type == ATK_DASH) {
            processDash(nowMs, ap, attack.facing, room, participantIds, attackerId, spec);
            return;
        }
        // 轻击：法师远程射线，其余近战扇形
        if (spec.lightRanged) {
            float dx = (float) Math.cos(attack.facing), dy = (float) Math.sin(attack.facing);
            long[] hit = raycastNearest(ap[0], ap[1], dx, dy, spec.lightRange, attackerId, participantIds);
            if (hit != null) {
                applyDamage(nowMs, room, participantIds, attackerId, hit[0], spec.lightDamage);
                // 广播射线终点（供客户端画实际命中长度的细光线）
                float hitDist = Float.intBitsToFloat((int) hit[1]);
                broadcastBeam(room, attackerId, ap[0], ap[1],
                        ap[0] + dx * hitDist, ap[1] + dy * hitDist, 0); // 0=法师轻击光线
            }
        } else {
            long targetId = findNearestInCone(ap, attack.facing, spec.lightRange,
                    (float) Math.toRadians(spec.lightHalfAngleDeg), attackerId, participantIds);
            if (targetId >= 0) {
                int dmg = spec.lightDamage;
                // 刺客背后命中 ×1.6（22 -> 35）
                if (atk.classId == ClassConfig.CLASS_ASSASSIN && isBackstab(attackerId, targetId)) {
                    dmg = (int) Math.round(dmg * 1.6f); // 22*1.6=35.2 -> 35
                }
                applyDamage(nowMs, room, participantIds, attackerId, targetId, dmg);
            }
        }
    }

    /**
     * 广播一条光线/冰锥轨迹（供客户端按实际命中距离绘制，不新增协议字段）。
     * 复用 SkillEvent：hit_count=-2 光线 / -3 冰锥；x/y=终点；radius=起点X；damage=起点Y*100。
     * 负数 hit_count 绝不会与真实命中数(0~3)冲突。
     */
    private static void broadcastBeam(Room room, long attackerId, float x0, float y0, float x1, float y1, int kind) {
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setSkillEvent(GameProto.SkillEvent.newBuilder()
                        .setCasterId((int) attackerId)
                        .setSkillId(kind)
                        .setX(x1).setY(y1)
                        .setRadius(x0)
                        .setDamage((int) Math.round(y0 * 100))
                        .setHitCount(kind == 1 ? -3 : -2))
                .build());
    }

    /** 结算到期的重击前摇：用发起时刻的 facing 判定，法师冰锥带减速 */
    private void resolvePendingHeavies(long nowMs, Room room, List<Long> participantIds) {
        for (int i = pendingHeavies.size() - 1; i >= 0; i--) {
            PendingHeavy h = pendingHeavies.get(i);
            if (nowMs < h.executeAtMs) continue;
            pendingHeavies.remove(i);
            CombatState atk = combatState(h.attackerId);
            if (!atk.alive) continue;
            ClassConfig.Spec spec = ClassConfig.of(atk.classId);
            float[] ap = positions.get(h.attackerId);
            if (ap == null) continue;

            if (spec.heavyRanged) {
                // 法师冰锥：8m 射线，命中最近敌人，35 伤 + 减速 30% 3s
                float dx = (float) Math.cos(h.facingAtStart), dy = (float) Math.sin(h.facingAtStart);
                long[] hit = raycastNearest(ap[0], ap[1], dx, dy, spec.heavyRange, h.attackerId, participantIds);
                if (hit != null) {
                    applyDamage(nowMs, room, participantIds, h.attackerId, hit[0], spec.heavyDamage);
                    combatState(hit[0]).applySlow(0.7f, 3000L);
                }
                float dist = hit != null ? Float.intBitsToFloat((int) hit[1]) : spec.heavyRange;
                broadcastBeam(room, h.attackerId, ap[0], ap[1],
                        ap[0] + dx * dist, ap[1] + dy * dist, 1); // 1=冰锥
            } else {
                long targetId = findNearestInCone(ap, h.facingAtStart, spec.heavyRange,
                        (float) Math.toRadians(spec.heavyHalfAngleDeg), h.attackerId, participantIds);
                if (targetId >= 0) {
                    applyDamage(nowMs, room, participantIds, h.attackerId, targetId, spec.heavyDamage);
                }
            }
        }
    }

    /** 突进/后跃：沿 facing 位移（分步走碰撞，撞墙停前），对终点前方敌人造成伤害（法师后跃无伤） */
    private void processDash(long nowMs, float[] ap, float facing, Room room,
                             List<Long> participantIds, long attackerId, ClassConfig.Spec spec) {
        float vx = (float) Math.cos(facing), vy = (float) Math.sin(facing);
        final int steps = 30;
        float stepLen = spec.dashDistance / steps;
        for (int i = 0; i < steps; i++) {
            ap[0] += vx * stepLen;
            ap[1] += vy * stepLen;
            resolveCollisions(ap); // 撞墙即被推出，累计位移自然小于配置距离
        }
        ap[2] = facing;
        System.out.println("[战斗] 突进 attacker=" + attackerId + " 距离=" + spec.dashDistance
                + " 终点=(" + ap[0] + ", " + ap[1] + ")");
        if (spec.dashDamage <= 0) return; // 法师后跃不造成伤害
        for (long tid : participantIds) {
            if (tid <= 0 || tid == attackerId) continue;
            if (!combatState(tid).alive) continue;
            float[] tp = positions.get(tid);
            if (tp == null) continue;
            float dx = tp[0] - ap[0], dy = tp[1] - ap[1];
            float dist = (float) Math.sqrt(dx * dx + dy * dy);
            if (dist - TARGET_RADIUS > DASH_HIT_RANGE || dist < 1e-4f) continue;
            float angleDiff = Math.abs(normalizeAngle((float) Math.atan2(dy, dx) - facing));
            if (angleDiff > DASH_HALF_ANGLE) continue;
            applyDamage(nowMs, room, participantIds, attackerId, tid, spec.dashDamage);
        }
    }

    /** 职业 K 技能（全部数值来自 ClassConfig.Spec），广播 SkillEvent，伤害逐个走 DamageEvent */
    private void processSkill(long nowMs, SkillInput skill, Room room, List<Long> participantIds) {
        long casterId = skill.casterId;
        CombatState caster = combatState(casterId);
        if (!caster.alive) return;
        ClassConfig.Spec spec = ClassConfig.of(caster.classId);
        if (skill.skillId != spec.skillId) return;

        long elapsed = nowMs - caster.lastSkillMs;
        if (elapsed < spec.skillCooldownMs - COOLDOWN_TOLERANCE_MS) {
            sendCooldown(room, casterId, 100 + skill.skillId, spec.skillCooldownMs - elapsed);
            return;
        }
        caster.lastSkillMs = nowMs;
        float[] cp = positions.computeIfAbsent(casterId, ArenaWorld::spawnState);

        // 坦克护盾：2 秒内免疫伤害，不产生 AOE
        if (spec.skillIsShield) {
            caster.shieldUntilMs = nowMs + spec.skillShieldMs;
            broadcastShield(room, casterId, spec.skillShieldMs);
            System.out.println("[技能] 护盾 caster=" + casterId + " 持续=" + spec.skillShieldMs + "ms");
            return;
        }

        // 刺客影袭：沿 facing 闪现 3.5m（走碰撞，穿墙要挡），落地对 1.8m 内敌人 35 伤
        if (spec.skillIsBlink) {
            float vx = (float) Math.cos(skill.facing), vy = (float) Math.sin(skill.facing);
            for (int i = 0; i < 35; i++) {
                cp[0] += vx * 0.1f; cp[1] += vy * 0.1f;
                resolveCollisions(cp);
            }
            cp[2] = skill.facing;
        }

        int hitCount = 0;
        if (spec.skillRadius > 0f) {
            for (long tid : participantIds) {
                if (tid <= 0 || tid == casterId) continue;
                if (!combatState(tid).alive) continue;
                float[] tp = positions.get(tid);
                if (tp == null) continue;
                float dx = tp[0] - cp[0], dy = tp[1] - cp[1];
                float dist = (float) Math.sqrt(dx * dx + dy * dy);
                if (dist - TARGET_RADIUS > spec.skillRadius) continue;
                applyDamage(nowMs, room, participantIds, casterId, tid, spec.skillDamage);
                if (spec.skillSlowValue > 0f) combatState(tid).applySlow(spec.skillSlowValue, spec.skillSlowMs);
                hitCount++;
            }
        }
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setSkillEvent(GameProto.SkillEvent.newBuilder()
                        .setCasterId((int) casterId)
                        .setSkillId(skill.skillId)
                        .setX(cp[0]).setY(cp[1])
                        .setRadius(spec.skillRadius)
                        .setDamage(spec.skillDamage)
                        .setHitCount(hitCount))
                .build());
        System.out.println("[技能] " + spec.skillName + " caster=" + casterId
                + " 命中=" + hitCount + " 半径=" + spec.skillRadius + " 伤害=" + spec.skillDamage);
    }

    /** 广播护盾事件（复用 SkillEvent：hit_count=-1 表示护盾开启，radius=持续秒数） */
    private static void broadcastShield(Room room, long casterId, long durationMs) {
        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setSkillEvent(GameProto.SkillEvent.newBuilder()
                        .setCasterId((int) casterId)
                        .setSkillId(1)
                        .setRadius(durationMs / 1000f)
                        .setHitCount(-1))
                .build());
    }

    /**
     * 统一伤害结算（真人与 bot 共用同一 DamageEvent / KillEvent 广播链路）。
     * bot 的 score 恒 0；真人击杀任意目标（含 bot）都 score+1。
     */
    private void applyDamage(long nowMs, Room room, List<Long> participantIds,
                             long attackerId, long targetId, int damage) {
        CombatState atk = combatState(attackerId);
        CombatState target = combatState(targetId);
        // 坦克护盾期间完全免疫；坦克受到的所有伤害 ×0.7
        if (target.isShielded(nowMs)) {
            System.out.println("[战斗] 护盾免疫 attacker=" + attackerId + " -> target=" + targetId + " damage=" + damage);
            broadcastToRoom(room, GameProto.Packet.newBuilder()
                    .setDamageEvent(GameProto.DamageEvent.newBuilder()
                            .setTargetId((int) targetId)
                            .setAttackerId((int) attackerId)
                            .setDamage(0)
                            .setRemainHp(target.hp))
                    .build());
            return;
        }
        float takenMult = ClassConfig.of(target.classId).damageTakenMult;
        int actualDamage = Math.max(1, Math.round(damage * takenMult));
        target.hp = Math.max(0, target.hp - actualDamage);
        boolean targetIsBot = isBot(room, targetId);

        broadcastToRoom(room, GameProto.Packet.newBuilder()
                .setDamageEvent(GameProto.DamageEvent.newBuilder()
                        .setTargetId((int) targetId)
                        .setAttackerId((int) attackerId)
                        .setDamage(actualDamage)
                        .setRemainHp(target.hp))
                .build());
        System.out.println("[战斗] 命中 attacker=" + attackerId + " -> target=" + targetId
                + " damage=" + actualDamage + " remainHp=" + target.hp);

        if (target.hp <= 0) {
            target.alive = false;
            target.pendingRespawn = true;
            // bot 死后 3 秒随机重生，真人 2.5 秒回出生点
            target.respawnAtMs = nowMs + (targetIsBot ? Bot.RESPAWN_DELAY_MS : CombatState.RESPAWN_DELAY_MS);

            // ---- 第 22 轮：击杀积分 + 连杀倍数 + 抢金币分（真人与 bot 同样适用） ----
            // 2 秒内连续击杀累加连杀数，超时重置为 1
            if (nowMs - atk.lastKillMs <= STREAK_WINDOW_MS) atk.streak++;
            else atk.streak = 1;
            atk.lastKillMs = nowMs;
            int mult = atk.streak <= 1 ? 1 : (atk.streak == 2 ? 2 : (atk.streak == 3 ? 4 : 8));
            int killBonus = KILL_BASE_SCORE * mult;
            atk.addKillScore(killBonus);
            // 抢走被击杀者当前金币分的 50%（整数除法），被抢方同步扣除
            int steal = target.coinScore / 2;
            atk.coinScore += steal;
            target.coinScore -= steal;
            // 击杀/死亡计数与连杀清零
            atk.kills++;
            atk.score += 1; // 兼容旧 score 字段（PlayerState.score 现填 kills）
            target.onDeath();
            target.streak = 0;

            broadcastToRoom(room, GameProto.Packet.newBuilder()
                    .setKillEvent(GameProto.KillEvent.newBuilder()
                            .setKillerId((int) attackerId)
                            .setVictimId((int) targetId))
                    .build());
            // 连杀 >=2 额外广播 StreakEvent
            if (atk.streak >= 2) {
                broadcastToRoom(room, GameProto.Packet.newBuilder()
                        .setStreakEvent(GameProto.StreakEvent.newBuilder()
                                .setPlayerId(attackerId)
                                .setStreak(atk.streak)
                                .setMultiplier(mult)
                                .setBonusScore(killBonus))
                        .build());
            }
            System.out.println("[战斗] 击杀 killer=" + attackerId + " victim=" + targetId
                    + " kills=" + atk.kills + " 连杀=" + atk.streak + "x" + mult
                    + " 击杀分+" + killBonus + " 抢金币+" + steal
                    + " " + (targetIsBot ? "3秒后重生" : "2.5秒后复活"));
        }
    }

    /** 占点能量柱：每个存活参战者按所在圈累计秒数，满 2 秒广播事件并授予 buff 15 秒 */
    private void processCaptureZones(Room room, List<Long> participantIds) {
        for (CaptureZone zone : ZONES) {
            for (long pid : participantIds) {
                CombatState cs = combatState(pid);
                if (!cs.alive) {
                    zone.reset(pid);
                    continue;
                }
                float[] p = positions.get(pid);
                if (p == null || !zone.contains(p[0], p[1])) {
                    zone.reset(pid); // 走出圈清零
                    continue;
                }
                if (zone.accumulate(pid, FIXED_DT)) {
                    cs.addOrRefreshBuff(zone.buffType, zone.buffValue, BuffState.DEFAULT_DURATION_MS);
                    broadcastToRoom(room, GameProto.Packet.newBuilder()
                            .setZoneClaimEvent(GameProto.ZoneClaimEvent.newBuilder()
                                    .setPlayerId((int) pid)
                                    .setZoneId(zone.zoneId)
                                    .setBuffType(zone.buffType))
                            .build());
                    System.out.println("[占点] pid=" + pid + " 占领 zone=" + zone.zoneId
                            + " 获得buff=" + zone.buffType + " 15秒");
                }
            }
        }
    }

    /** 自动复活：真人在出生点、bot 在随机位置满血重生，广播 RespawnEvent */
    private void processRespawns(long nowMs, Room room, List<Long> participantIds) {
        for (long pid : participantIds) {
            CombatState cs = combatState(pid);
            if (!cs.pendingRespawn || nowMs < cs.respawnAtMs) continue;

            cs.hp = cs.maxHp; // 按职业最大生命回满
            cs.alive = true;
            cs.pendingRespawn = false;
            cs.respawnAtMs = -1L;
            cs.shieldUntilMs = -1L;
            cs.slowUntilMs = -1L;
            cs.slowMult = 1.0f;

            boolean bot = isBot(room, pid);
            float[] spawn = bot ? botRandomSpawn() : spawnState(pid);
            positions.put(pid, new float[] { spawn[0], spawn[1], spawn[2] });
            inputs.put(pid, new int[] { 0, 0 }); // 清掉残留输入，避免复活瞬间移动

            broadcastToRoom(room, GameProto.Packet.newBuilder()
                    .setRespawnEvent(GameProto.RespawnEvent.newBuilder()
                            .setPlayerId((int) pid)
                            .setPosX(spawn[0])
                            .setPosY(spawn[1])
                            .setHp(cs.hp))
                    .build());
            System.out.println("[战斗] " + (bot ? "训练机重生" : "复活") + " pid=" + pid
                    + " hp=" + cs.hp + " pos=(" + spawn[0] + ", " + spawn[1] + ")");
        }
    }

    /** 向房间内所有在线真人客户端发送一个 Packet */
    private static void broadcastToRoom(Room room, GameProto.Packet packet) {
        for (Session s : room.getMembers().values()) {
            if (s.getChannel().isActive()) {
                SessionManager.getInstance().send(s.getChannel(), packet);
            }
        }
    }

    /**
     * 推进单个参战者一个 tick：死亡不移动；存活则按输入移动 + 障碍碰撞 + 边界钳制。
     * bot 使用较慢的 Bot.MOVE_SPEED（4.0），真人使用 MOVE_SPEED（6.0）。
     */
    private float[] stepPlayer(long playerId, boolean bot) {
        float[] state = positions.computeIfAbsent(playerId, bot ? ArenaWorld::botSpawnState : ArenaWorld::spawnState);
        CombatState cs = combatState(playerId);
        if (!cs.alive) return state; // 死亡不参与移动

        int[] input = inputs.get(playerId);
        int dx = input != null ? input[0] : 0;
        int dy = input != null ? input[1] : 0;

        if (dx != 0 || dy != 0) {
            float speed = bot ? Bot.MOVE_SPEED : ClassConfig.of(cs.classId).moveSpeed;
            speed *= cs.speedMultiplier(nowMs()); // 占点移速 bit0 与减速 bit3 叠乘
            float len = (float) Math.sqrt(dx * dx + dy * dy);
            state[0] += (dx / len) * speed * FIXED_DT;
            state[1] += (dy / len) * speed * FIXED_DT;
            state[2] = (float) Math.atan2(dy, dx);
        }

        resolveCollisions(state);
        return state;
    }

    /**
     * 圆（半径 PLAYER_RADIUS）与矩形障碍碰撞推出：沿穿透最小的轴推出，
     * 多轮迭代处理角落同时接触多个障碍的情况，最后钳制在 ±20 边界内。
     */
    private static void resolveCollisions(float[] state) {
        for (int iter = 0; iter < 3; iter++) {
            boolean hit = false;
            for (Obstacle o : OBSTACLES) {
                float halfW = o.width * 0.5f + PLAYER_RADIUS;
                float halfH = o.height * 0.5f + PLAYER_RADIUS;
                float dx = state[0] - o.centerX;
                float dy = state[1] - o.centerY;
                float overlapX = halfW - Math.abs(dx);
                float overlapY = halfH - Math.abs(dy);
                if (overlapX > 0f && overlapY > 0f) {
                    hit = true;
                    if (overlapX < overlapY) {
                        state[0] += (dx >= 0f ? 1f : -1f) * overlapX;
                    } else {
                        state[1] += (dy >= 0f ? 1f : -1f) * overlapY;
                    }
                }
            }
            if (!hit) break;
        }
        float limit = ARENA_HALF_SIZE - PLAYER_RADIUS;
        state[0] = clamp(state[0], -limit, limit);
        state[1] = clamp(state[1], -limit, limit);
    }

    /** 真人出生位置：按 playerId 均匀分布在半径 3 的圆环上，避开原点障碍 */
    private static float[] spawnState(long playerId) {
        double angle = (playerId % 8) * (Math.PI / 4.0);
        return new float[] {
            (float) (Math.cos(angle) * 3.0),
            (float) (Math.sin(angle) * 3.0),
            (float) angle
        };
    }

    /** bot 初始位置：远离原点障碍的半径 8 圆环上 */
    private static float[] botSpawnState(long playerId) {
        double angle = (playerId % 8) * (Math.PI / 4.0) + 0.3;
        return new float[] {
            (float) (Math.cos(angle) * 8.0),
            (float) (Math.sin(angle) * 8.0),
            (float) angle
        };
    }

    /** bot 随机重生位置：±16 内随机，并用碰撞推出保证不落在障碍里 */
    private float[] botRandomSpawn() {
        float[] p = new float[] { randomRange(-16f, 16f), randomRange(-16f, 16f), 0f };
        resolveCollisions(p);
        return p;
    }

    private float randomRange(float min, float max) {
        return min + random.nextFloat() * (max - min);
    }

    /** 把角度归一化到 [-π, π] */
    private static float normalizeAngle(float a) {
        while (a > Math.PI) a -= (float) (2 * Math.PI);
        while (a < -Math.PI) a += (float) (2 * Math.PI);
        return a;
    }

    private static int clampDir(int v) {
        return v > 0 ? 1 : (v < 0 ? -1 : 0);
    }

    private static long nowMs() { return System.currentTimeMillis(); }

    private static float clamp(float v, float min, float max) {
        return Math.max(min, Math.min(max, v));
    }
}
