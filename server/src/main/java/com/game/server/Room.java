package com.game.server;

import com.game.protocol.GameProto;
import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * 单个房间（服务端权威）：持有一个房间的成员集合，并能组装玩家列表广播。
 *
 * 设计要点：
 *   - 房间号、房主、成员列表全部由服务端生成与维护，客户端只展示；
 *   - members 用 ConcurrentHashMap：IO 线程（加入/退出）与 tick 线程（广播位置）并发访问安全；
 *   - 玩家列表广播是「全量快照」，客户端直接覆盖本地缓存，避免增量同步带来的不一致。
 */
public class Room {
    private final String roomId;     // 服务端分配的房间号
    private final String roomName;   // 房间展示名（可留空，用默认名）
    private final long ownerId;      // 房主 playerId
    private final long createTime;   // 创建时间（毫秒）

    // playerId -> Session，保持成员与连接的对应关系，便于精准推送给房间内客户端
    private final Map<Long, Session> members = new ConcurrentHashMap<>();
    // 房间内的 AI 训练机（无 TCP 连接，由 ArenaWorld 的 tick 驱动；一房可多个，便于单人局也能打出连杀）
    private final java.util.List<Bot> bots = new java.util.ArrayList<>();

    // ---- 第 22 轮：3 分钟计分赛每房间状态（仅 ArenaWorld 的 tick 线程读写） ----
    public static final long MATCH_DURATION_MS = 180000L; // 单局时长 3 分钟
    public int phase = 0;           // 0=等待 1=进行中 2=已结束
    public int roundIndex = 0;      // 第几局（从 1 开始）
    public long matchEndMs = 0L;    // 本局结束时刻
    public long lastStatePushMs = 0L; // 上次推送 MatchStateEvent 的时刻
    public long lastResultMs = 0L;  // 本局结算时刻（用于 15 秒冻结展示）

    /** 第 22 轮：单个金币刷新点（位置固定，只有存在/冷却两种状态） */
    public static final class CoinSpot {
        public final int coinId;
        public final float x;
        public final float y;
        public boolean active = true;      // true=在场可拾取
        public long respawnAtMs = 0L;      // 冷却结束的重生时刻
        public CoinSpot(int coinId, float x, float y) {
            this.coinId = coinId;
            this.x = x;
            this.y = y;
        }
    }

    // 6 个固定金币刷新点（已避开 5 处障碍与 3 个占点柱）
    private static final float[][] COIN_SPAWNS = {
        {  0f,  14f }, {  0f, -14f }, { 14f,   6f },
        {-14f,  -6f }, {  9f,  12f }, { -9f, -12f },
    };
    private final List<CoinSpot> coins = new ArrayList<>();

    public Room(String roomId, String roomName, long ownerId) {
        this.roomId = roomId;
        this.roomName = (roomName == null || roomName.trim().isEmpty())
                ? "房间" + roomId : roomName.trim();
        this.ownerId = ownerId;
        this.createTime = System.currentTimeMillis();
        for (int i = 0; i < COIN_SPAWNS.length; i++) {
            coins.add(new CoinSpot(i, COIN_SPAWNS[i][0], COIN_SPAWNS[i][1]));
        }
    }

    /** 第 22 轮：返回本房间 6 个金币点 */
    public List<CoinSpot> coins() { return coins; }

    /** 第 22 轮：开新一局——局号+1、3 分钟倒计时、6 个金币全刷出 */
    public void startRound(long nowMs) {
        roundIndex++;
        phase = 1;
        matchEndMs = nowMs + MATCH_DURATION_MS;
        lastStatePushMs = 0L;
        lastResultMs = 0L;
        for (CoinSpot c : coins) {
            c.active = true;
            c.respawnAtMs = 0L;
        }
    }

    /** 第 22 轮：结束本局，进入结算冻结展示 */
    public void endRound(long nowMs) {
        phase = 2;
        lastResultMs = nowMs;
    }

    /** 第 22 轮：本局是否进行中 */
    public boolean isRunning() { return phase == 1; }

    public String getRoomId() { return roomId; }
    public String getRoomName() { return roomName; }
    public long getOwnerId() { return ownerId; }
    public long getCreateTime() { return createTime; }
    public Map<Long, Session> getMembers() { return members; }
    /** 房间内全部训练机（顺序即生成顺序） */
    public java.util.List<Bot> bots() { return bots; }
    /** 兼容旧调用：取第一个训练机，没有则返回 null */
    public Bot getBot() { return bots.isEmpty() ? null : bots.get(0); }
    public void addBot(Bot b) { bots.add(b); }
    public void setBot(Bot b) { bots.clear(); if (b != null) bots.add(b); }
    public int size() { return members.size(); }
    public boolean isEmpty() { return members.isEmpty(); }
    public boolean isFull(int maxPlayers) { return members.size() >= maxPlayers; }
    public boolean contains(long playerId) { return members.containsKey(playerId); }

    public void addMember(Session session) {
        if (session == null || session.getPlayerId() <= 0) return;
        members.put(session.getPlayerId(), session);
    }

    public void removeMember(long playerId) {
        members.remove(playerId);
    }

    /**
     * 组装「房间玩家列表广播」全量快照。
     * 玩家昵称暂时复用登录账号；后续接数据库时换成玩家表里的昵称即可。
     */
    public GameProto.RoomPlayerListBroadcast buildPlayerList() {
        GameProto.RoomPlayerListBroadcast.Builder builder = GameProto.RoomPlayerListBroadcast.newBuilder()
                .setRoomId(roomId)
                .setHostPlayerId(ownerId);

        for (Session session : members.values()) {
            builder.addPlayers(GameProto.RoomPlayer.newBuilder()
                    .setPlayerId(session.getPlayerId())
                    .setPlayerName(displayName(session))
                    .setIsHost(session.getPlayerId() == ownerId)
                    .setIsReady(false)   // 准备状态预留给开局逻辑
                    .build());
        }
        return builder.build();
    }

    /** 展示名：优先用账号，未登录时退化为“玩家+ID” */
    private static String displayName(Session session) {
        String account = session.getAccount();
        if (account == null || account.trim().isEmpty()) {
            return "玩家" + session.getPlayerId();
        }
        return account;
    }
}
