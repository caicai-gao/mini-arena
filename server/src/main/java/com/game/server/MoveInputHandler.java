package com.game.server;

import com.game.protocol.GameProto;
import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.ChannelInboundHandlerAdapter;

/**
 * 移动输入处理器：只拦截 MoveInputReq，其余消息原样透传。
 *
 * 设计要点：
 *   - 继承 ChannelInboundHandlerAdapter 而非 SimpleChannelInboundHandler，
 *     以便对非移动消息手动 ctx.fireChannelRead 透传给后面的 GameMessageHandler，
 *     从而完全不改动现有登录 / 心跳 / 房间代码；
 *   - channelInactive 在 GameMessageHandler 注销会话之前执行（本 handler 排在 logic 前），
 *     此时仍能从 SessionManager 取到 playerId，及时清除竞技场中的玩家位置状态。
 */
public class MoveInputHandler extends ChannelInboundHandlerAdapter {

    /** 收到解码后的 Packet：仅处理移动输入，其它消息继续向后传播 */
    @Override
    public void channelRead(ChannelHandlerContext ctx, Object msg) throws Exception {
        if (msg instanceof GameProto.Packet) {
            GameProto.Packet packet = (GameProto.Packet) msg;
            if (packet.getBodyCase() == GameProto.Packet.BodyCase.MOVE_INPUT_REQ) {
                Session session = SessionManager.getInstance().getSession(ctx.channel());
                // 只接受已登录玩家的输入，避免未登录连接污染竞技场
                if (session != null && session.getPlayerId() > 0) {
                    GameProto.MoveInputReq req = packet.getMoveInputReq();
                    ArenaWorld.getInstance().onMoveInput(
                            session.getPlayerId(), req.getMoveX(), req.getMoveY());
                }
                return; // 移动输入已消费，不再向下传播
            }
        }
        // 心跳 / 登录 / 房间等消息透传给后续处理器
        ctx.fireChannelRead(msg);
    }

    /** 连接关闭：清除该玩家在竞技场中的位置状态，再让后续处理器注销会话 */
    @Override
    public void channelInactive(ChannelHandlerContext ctx) throws Exception {
        Session session = SessionManager.getInstance().getSession(ctx.channel());
        if (session != null && session.getPlayerId() > 0) {
            ArenaWorld.getInstance().removePlayer(session.getPlayerId());
            System.out.println("[移动] 玩家断线，清除位置状态 playerId=" + session.getPlayerId());
        }
        super.channelInactive(ctx);
    }
}
