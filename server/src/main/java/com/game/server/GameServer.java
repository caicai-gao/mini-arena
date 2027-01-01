package com.game.server;

import com.game.protocol.GameProto;
import com.game.server.db.MatchRecordStore;
import com.game.server.db.RecordHttpServer;
import io.netty.bootstrap.ServerBootstrap;
import io.netty.channel.Channel;
import io.netty.channel.ChannelInitializer;
import io.netty.channel.ChannelOption;
import io.netty.channel.EventLoopGroup;
import io.netty.channel.nio.NioEventLoopGroup;
import io.netty.channel.socket.SocketChannel;
import io.netty.channel.socket.nio.NioServerSocketChannel;
import io.netty.handler.codec.LengthFieldPrepender;
import io.netty.handler.codec.protobuf.ProtobufDecoder;
import io.netty.handler.codec.protobuf.ProtobufEncoder;
import io.netty.handler.timeout.IdleStateHandler;

/**
 * Netty TCP 游戏服务器启动入口，监听 8888 端口。
 *
 * 每个连接的 Pipeline（入站从 head 到 tail，出站从 tail 到 head）：
 *   入站：IdleStateHandler -> PacketFrameDecoder(剥长度头) -> ProtobufDecoder -> HeartbeatHandler -> MoveInputHandler -> CombatInputHandler -> GameMessageHandler
 *   出站：GameMessageHandler -> ProtobufEncoder -> LengthFieldPrepender(加 4 字节长度头)
 */
public class GameServer {
    public static final int PORT = 8888;
    public static final int MAX_FRAME_LENGTH = 1024 * 1024; // 单帧最大 1 MB
    public static final int READ_IDLE_SECONDS = 15;         // 读空闲 15 秒判定掉线（客户端 5 秒发一次心跳）

    public static void main(String[] args) throws InterruptedException {
        // 持久层必须先于 tick 起来：对局结束时直接用，避免第一局丢记录
        MatchRecordStore store = MatchRecordStore.getInstance();
        store.init();
        RecordHttpServer recordHttp = new RecordHttpServer(store);
        recordHttp.start(store.httpPort());

        // boss 负责接收连接，worker 负责处理连接上的读写事件
        EventLoopGroup bossGroup = new NioEventLoopGroup(1);
        EventLoopGroup workerGroup = new NioEventLoopGroup();

        try {
            ServerBootstrap bootstrap = new ServerBootstrap();
            bootstrap.group(bossGroup, workerGroup)
                    .channel(NioServerSocketChannel.class)
                    .option(ChannelOption.SO_BACKLOG, 1024)
                    .childOption(ChannelOption.TCP_NODELAY, true)   // 关闭 Nagle，降低小包延迟
                    .childOption(ChannelOption.SO_KEEPALIVE, true)
                    .childHandler(new ChannelInitializer<SocketChannel>() {
                        @Override
                        protected void initChannel(SocketChannel ch) {
                            // 1. 读空闲检测：超过 READ_IDLE_SECONDS 无数据触发 IdleStateEvent
                            ch.pipeline().addLast("idle", new IdleStateHandler(0, 0, READ_IDLE_SECONDS));

                            // 2. 入站：4 字节大端长度解码，剥离长度头
                            ch.pipeline().addLast("frameDecoder", new PacketFrameDecoder(MAX_FRAME_LENGTH));

                            // 3. 出站：给编码后的 Protobuf 数据加上 4 字节大端长度头
                            ch.pipeline().addLast("frameEncoder", new LengthFieldPrepender(4));

                            // 4. 入站：Protobuf 字节 -> Packet 对象
                            ch.pipeline().addLast("protobufDecoder",
                                    new ProtobufDecoder(GameProto.Packet.getDefaultInstance()));

                            // 5. 出站：Packet 对象 -> Protobuf 字节
                            ch.pipeline().addLast("protobufEncoder", new ProtobufEncoder());

                            // 6. 心跳超时处理（不消费业务消息）
                            ch.pipeline().addLast("heartbeat", new HeartbeatHandler());

                            // 7. 移动输入拦截（只消费 MoveInputReq，其余透传给 logic）
                            //    放在 logic 之前，保证 channelInactive 时先于会话注销清理位置状态
                            ch.pipeline().addLast("move", new MoveInputHandler());

                            // 8. 战斗输入拦截（只消费 AttackReq / RespawnReq，其余透传）
                            ch.pipeline().addLast("combat", new CombatInputHandler());

                            // 9. 业务处理：会话维护 + 心跳回包 + 登录处理（保持原样）
                            ch.pipeline().addLast("logic", new GameMessageHandler());
                        }
                    });

            Channel serverChannel = bootstrap.bind(PORT).sync().channel();
            // 启动 20Hz 服务端权威 tick 循环
            GameTickLoop.getInstance().start();
            System.out.println("游戏服务器已启动，监听端口 " + PORT);
            System.out.println("登录测试账号：任意非空账号，密码 123456");

            // 阻塞等待服务器关闭
            serverChannel.closeFuture().sync();
        } finally {
            GameTickLoop.getInstance().stop();
            recordHttp.stop();
            store.shutdown();
            bossGroup.shutdownGracefully();
            workerGroup.shutdownGracefully();
        }
    }
}
