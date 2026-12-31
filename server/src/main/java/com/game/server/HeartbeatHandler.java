package com.game.server;

import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.ChannelInboundHandlerAdapter;
import io.netty.handler.timeout.IdleState;
import io.netty.handler.timeout.IdleStateEvent;

/**
 * 心跳检测处理器：与 pipeline 中最前面的 IdleStateHandler 配合工作。
 *
 * 当读空闲时间超过阈值（客户端心跳间隔的数倍）时，判定客户端掉线并关闭连接，
 * 从而触发 SessionManager 的会话清理，避免僵尸连接占用资源。
 *
 * 注意：本类只处理空闲事件，不消费 Packet 消息，消息会继续传给后面的业务处理器。
 */
public class HeartbeatHandler extends ChannelInboundHandlerAdapter {
    @Override
    public void userEventTriggered(ChannelHandlerContext ctx, Object evt) throws Exception {
        if (evt instanceof IdleStateEvent) {
            IdleStateEvent event = (IdleStateEvent) evt;
            if (event.state() == IdleState.READER_IDLE) {
                System.out.println("[心跳检测] 读空闲超时，关闭连接: " + ctx.channel().remoteAddress());
                ctx.close();
                return;
            }
        }
        super.userEventTriggered(ctx, evt);
    }
}
