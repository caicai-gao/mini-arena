package com.game.server;

import com.game.protocol.GameProto;
import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.SimpleChannelInboundHandler;
import java.util.concurrent.atomic.AtomicLong;

/**
 * 业务消息处理器：接收解码后的 Packet，按 oneof 类型分发，
 * 同时在连接建立/关闭时维护会话生命周期。
 */
public class GameMessageHandler extends SimpleChannelInboundHandler<GameProto.Packet> {
    // 演示用的玩家 ID 生成器；正式项目应持久化到数据库
    private static final AtomicLong PLAYER_ID_GENERATOR = new AtomicLong(10000);

    /** 连接建立：注册会话 */
    @Override
    public void channelActive(ChannelHandlerContext ctx) throws Exception {
        SessionManager.getInstance().addSession(ctx.channel());
        System.out.println("[会话] 新连接 " + ctx.channel().remoteAddress()
                + "，当前在线: " + SessionManager.getInstance().getOnlineCount());
        super.channelActive(ctx);
    }

    /** 连接关闭：先退房间，再注销会话 */
    @Override
    public void channelInactive(ChannelHandlerContext ctx) throws Exception {
        // 注意顺序：先拿 session 做房间清理，再注销会话，否则清理时拿不到 playerId
        Session session = SessionManager.getInstance().getSession(ctx.channel());
        if (session != null) {
            RoomManager.getInstance().leaveRoom(session);
        }
        SessionManager.getInstance().removeSession(ctx.channel());
        System.out.println("[会话] 连接关闭 " + ctx.channel().remoteAddress()
                + "，当前在线: " + SessionManager.getInstance().getOnlineCount());
        super.channelInactive(ctx);
    }

    /** 按消息类型分发 */
    @Override
    protected void channelRead0(ChannelHandlerContext ctx, GameProto.Packet packet) {
        switch (packet.getBodyCase()) {
            case HEART_BEAT_REQ:
                handleHeartBeat(ctx, packet.getHeartBeatReq());
                break;
            case LOGIN_REQ:
                handleLogin(ctx, packet.getLoginReq());
                break;
            case CREATE_ROOM_REQ:
                handleCreateRoom(ctx, packet.getCreateRoomReq());
                break;
            case JOIN_ROOM_REQ:
                handleJoinRoom(ctx, packet.getJoinRoomReq());
                break;
            default:
                System.out.println("[消息] 忽略未处理的消息类型: " + packet.getBodyCase());
                break;
        }
    }

    /** 创建房间：房间号由服务端权威分配 */
    private void handleCreateRoom(ChannelHandlerContext ctx, GameProto.CreateRoomReq req) {
        Session session = SessionManager.getInstance().getSession(ctx.channel());
        RoomManager.getInstance().createRoom(session, req.getRoomName());
    }

    /** 加入房间：由 RoomManager 校验是否存在 / 是否满员 */
    private void handleJoinRoom(ChannelHandlerContext ctx, GameProto.JoinRoomReq req) {
        Session session = SessionManager.getInstance().getSession(ctx.channel());
        RoomManager.getInstance().joinRoom(session, req.getRoomId());
    }

    /** 心跳：原样回传 client_time，附带服务端时间，供客户端计算 RTT */
    private void handleHeartBeat(ChannelHandlerContext ctx, GameProto.HeartBeatReq req) {
        GameProto.Packet rsp = GameProto.Packet.newBuilder()
                .setHeartBeatRsp(GameProto.HeartBeatRsp.newBuilder()
                        .setClientTime(req.getClientTime())
                        .setServerTime(System.currentTimeMillis()))
                .build();
        SessionManager.getInstance().send(ctx.channel(), rsp);
    }

    /** 登录：演示校验（账号非空且密码为 123456），并绑定玩家 ID 到会话 */
    private void handleLogin(ChannelHandlerContext ctx, GameProto.LoginReq req) {
        int code;
        String message;
        long playerId = 0;

        boolean passwordOk = "123456".equals(req.getPassword());
        boolean accountOk = !req.getAccount().isEmpty();
        boolean duplicate = false;

        if (!accountOk || !passwordOk) {
            code = 1;
            message = "账号或密码错误";
        } else {
            // 简单的重复登录检测：同一账号不允许在另一个会话登录
            for (Session s : SessionManager.getInstance().getAllSessions()) {
                if (s.getChannel() != ctx.channel() && req.getAccount().equals(s.getAccount())) {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate) {
                code = 2;
                message = "账号已在其他设备登录";
            } else {
                code = 0;
                message = "登录成功";
                playerId = PLAYER_ID_GENERATOR.incrementAndGet();
                Session session = SessionManager.getInstance().getSession(ctx.channel());
                if (session != null) {
                    session.setAccount(req.getAccount());
                    session.setPlayerId(playerId);
                }
            }
        }

        GameProto.Packet rsp = GameProto.Packet.newBuilder()
                .setLoginRsp(GameProto.LoginRsp.newBuilder()
                        .setCode(code)
                        .setMessage(message)
                        .setPlayerId(playerId))
                .build();
        SessionManager.getInstance().send(ctx.channel(), rsp);
        System.out.println("[登录] account=" + req.getAccount() + " code=" + code + " message=" + message);
    }

    /** 异常时关闭连接，让会话管理器回收资源 */
    @Override
    public void exceptionCaught(ChannelHandlerContext ctx, Throwable cause) {
        System.out.println("[异常] " + ctx.channel().remoteAddress() + " : " + cause.getMessage());
        ctx.close();
    }
}
