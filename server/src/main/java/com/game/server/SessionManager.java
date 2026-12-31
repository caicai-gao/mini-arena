package com.game.server;

import com.game.protocol.GameProto.Packet;
import io.netty.channel.Channel;
import io.netty.channel.group.ChannelGroup;
import io.netty.channel.group.DefaultChannelGroup;
import io.netty.util.AttributeKey;
import io.netty.util.concurrent.GlobalEventExecutor;
import java.util.Collection;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;

/**
 * 会话管理器（单例）：统一维护所有在线连接，提供单点发送与全服广播。
 */
public final class SessionManager {
    public static final SessionManager INSTANCE = new SessionManager();

    // 在 Channel 上绑定 Session 的键，方便 O(1) 反查
    private static final AttributeKey<Session> SESSION_KEY = AttributeKey.valueOf("game.session");

    private final Map<String, Session> sessions = new ConcurrentHashMap<>();
    private final ChannelGroup channelGroup = new DefaultChannelGroup(GlobalEventExecutor.INSTANCE);

    private SessionManager() { }

    public static SessionManager getInstance() { return INSTANCE; }

    /** 新连接建立时注册会话 */
    public Session addSession(Channel channel) {
        Session session = new Session(channel);
        channel.attr(SESSION_KEY).set(session);
        sessions.put(session.getSessionId(), session);
        channelGroup.add(channel);
        return session;
    }

    /** 连接关闭时移除会话 */
    public Session removeSession(Channel channel) {
        Session session = channel.attr(SESSION_KEY).getAndSet(null);
        if (session != null) {
            sessions.remove(session.getSessionId());
        }
        return session;
    }

    /** 根据 Channel 获取会话 */
    public Session getSession(Channel channel) {
        return channel.attr(SESSION_KEY).get();
    }

    /** 向指定连接发送一个 Packet（出站时自动经过 ProtobufEncoder 与长度前缀编码器） */
    public void send(Channel channel, Packet packet) {
        if (channel != null && channel.isActive()) {
            channel.writeAndFlush(packet);
        }
    }

    /** 向所有在线连接广播一个 Packet */
    public void broadcast(Packet packet) {
        channelGroup.writeAndFlush(packet);
    }

    public int getOnlineCount() {
        return sessions.size();
    }

    public Collection<Session> getAllSessions() {
        return sessions.values();
    }
}
