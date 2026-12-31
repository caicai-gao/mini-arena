package com.game.server;

import com.game.protocol.GameProto;
import java.util.Collection;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.atomic.AtomicInteger;

/**
 * 房间管理器（单例，服务端权威）：负责建房、加入、退出，以及玩家列表广播。
 *
 * 为什么放在服务端：
 *   房间号、房主、成员列表、人数上限全部由服务端裁决，客户端只发“我要建房 / 我要进房”，
 *   这样既符合服务端权威架构，也天然防止客户端伪造房间状态。
 *
 * 线程模型：
 *   IO 线程会并发调用 createRoom / joinRoom / leaveRoom，
 *   因此内部索引统一用 ConcurrentHashMap，避免加锁带来的复杂度。
 */
public final class RoomManager {
    public static final RoomManager INSTANCE = new RoomManager();

    /** 单个房间人数上限（迷你竞技场按 4 人设计） */
    public static final int MAX_PLAYERS_PER_ROOM = 4;

    // roomId -> Room
    private final Map<String, Room> rooms = new ConcurrentHashMap<>();
    // playerId -> roomId：保证一个玩家同一时刻只处于一个房间
    private final Map<Long, String> playerRoomIndex = new ConcurrentHashMap<>();
    // 房间号生成器，从 1001 起递增，便于口头报号/测试
    private final AtomicInteger roomIdGenerator = new AtomicInteger(1000);

    private RoomManager() { }

    public static RoomManager getInstance() { return INSTANCE; }

    /** 所有房间（tick 广播位置时按房间分组使用） */
    public Collection<Room> getRooms() { return rooms.values(); }

    public Room getRoom(String roomId) { return roomId == null ? null : rooms.get(roomId); }

    /** 查询玩家当前所在房间号，未加入返回 null */
    public String getRoomIdOfPlayer(long playerId) {
        return playerRoomIndex.get(playerId);
    }

    /**
     * 创建房间：先退掉旧房间（保证一人一房间），再分配新房号并广播玩家列表。
     */
    public void createRoom(Session session, String roomName) {
        if (session == null || session.getPlayerId() <= 0) {
            System.out.println("[房间] 创建失败：会话未登录");
            return;
        }

        leaveRoom(session); // 已在别的房间时先退出，避免一个玩家占两个房间

        String roomId = String.valueOf(roomIdGenerator.incrementAndGet());
        Room room = new Room(roomId, roomName, session.getPlayerId());
        room.addMember(session);
        rooms.put(roomId, room);
        playerRoomIndex.put(session.getPlayerId(), roomId);

        // 建房结果单独回包，客户端用它立即展示房间号
        GameProto.Packet rsp = GameProto.Packet.newBuilder()
                .setCreateRoomRsp(GameProto.CreateRoomRsp.newBuilder()
                        .setCode(0)
                        .setMessage("创建成功")
                        .setRoomId(roomId)
                        .setOwnerId(session.getPlayerId()))
                .build();
        SessionManager.getInstance().send(session.getChannel(), rsp);

        broadcastPlayerList(room);
        System.out.println("[房间] 创建成功 roomId=" + roomId
                + " owner=" + session.getPlayerId()
                + " name=" + room.getRoomName());

        // 单人可玩：建房后自动补 1 个 AI 训练机
        ArenaWorld.getInstance().spawnBot(room);
    }

    /**
     * 加入房间：校验房间存在、未满员，并把房间玩家列表全量广播给房内所有人。
     * 协议里没有专门的 JoinRoomRsp，加入成功以「收到房间玩家列表广播」为准。
     */
    public void joinRoom(Session session, String roomId) {
        if (session == null || session.getPlayerId() <= 0) {
            System.out.println("[房间] 加入失败：会话未登录");
            return;
        }
        if (roomId == null || roomId.trim().isEmpty()) {
            System.out.println("[房间] 加入失败：房间号为空");
            return;
        }
        roomId = roomId.trim();

        Room room = rooms.get(roomId);
        if (room == null) {
            System.out.println("[房间] 加入失败：房间不存在 roomId=" + roomId
                    + " playerId=" + session.getPlayerId());
            return;
        }

        // 重复加入同一个房间：直接再推一次列表，保证客户端状态刷新
        if (room.contains(session.getPlayerId())) {
            broadcastPlayerList(room);
            return;
        }

        if (room.isFull(MAX_PLAYERS_PER_ROOM)) {
            System.out.println("[房间] 加入失败：房间已满 roomId=" + roomId
                    + " playerId=" + session.getPlayerId());
            return;
        }

        leaveRoom(session); // 从旧房间退出后再进入新房间
        room.addMember(session);
        playerRoomIndex.put(session.getPlayerId(), roomId);

        broadcastPlayerList(room);
        System.out.println("[房间] 玩家加入 roomId=" + roomId
                + " playerId=" + session.getPlayerId()
                + " 当前人数=" + room.size());
    }

    /**
     * 退出房间：连接关闭、切换房间或创建新房间时调用。
     * 房间空了就销毁；还有人则推送最新玩家列表，并清理该玩家在竞技场中的位置状态。
     */
    public void leaveRoom(Session session) {
        if (session == null) return;
        long playerId = session.getPlayerId();
        if (playerId <= 0) return;

        String roomId = playerRoomIndex.remove(playerId);
        if (roomId == null) return;

        Room room = rooms.get(roomId);
        if (room == null) return;

        room.removeMember(playerId);
        // 同步清掉竞技场里的运动状态，避免 tick 广播出“幽灵玩家”
        ArenaWorld.getInstance().removePlayer(playerId);

        if (room.isEmpty()) {
            rooms.remove(roomId);
            System.out.println("[房间] 房间已空，销毁 roomId=" + roomId);
        } else {
            broadcastPlayerList(room);
            System.out.println("[房间] 玩家退出 roomId=" + roomId
                    + " playerId=" + playerId
                    + " 当前人数=" + room.size());
        }
    }

    /** 向房间内所有在线成员推送玩家列表全量快照 */
    public void broadcastPlayerList(Room room) {
        if (room == null) return;

        GameProto.Packet packet = GameProto.Packet.newBuilder()
                .setRoomPlayerListBroadcast(room.buildPlayerList())
                .build();

        for (Session member : room.getMembers().values()) {
            if (member.getChannel().isActive()) {
                SessionManager.getInstance().send(member.getChannel(), packet);
            }
        }
    }
}
