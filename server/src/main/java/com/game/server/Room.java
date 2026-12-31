package com.game.server;

import com.game.protocol.GameProto;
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
    // 房间内的 AI 训练机（每房 1 个，无 TCP 连接，由 ArenaWorld 的 tick 驱动）
    private volatile Bot bot;

    public Room(String roomId, String roomName, long ownerId) {
        this.roomId = roomId;
        this.roomName = (roomName == null || roomName.trim().isEmpty())
                ? "房间" + roomId : roomName.trim();
        this.ownerId = ownerId;
        this.createTime = System.currentTimeMillis();
    }

    public String getRoomId() { return roomId; }
    public String getRoomName() { return roomName; }
    public long getOwnerId() { return ownerId; }
    public long getCreateTime() { return createTime; }
    public Map<Long, Session> getMembers() { return members; }
    public Bot getBot() { return bot; }
    public void setBot(Bot bot) { this.bot = bot; }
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
