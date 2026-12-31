package com.game.server;

import io.netty.channel.Channel;
import java.util.UUID;

/**
 * 客户端会话：把一个 TCP 连接与玩家身份关联起来。
 */
public class Session {
    private final String sessionId;   // 会话唯一 ID
    private final Channel channel;    // 对应的 Netty 连接
    private final long createTime;    // 连接建立时间（毫秒）
    private long playerId;            // 登录成功后绑定的玩家 ID
    private String account;           // 登录成功后绑定的账号

    public Session(Channel channel) {
        this.sessionId = UUID.randomUUID().toString();
        this.channel = channel;
        this.createTime = System.currentTimeMillis();
    }

    public String getSessionId() { return sessionId; }
    public Channel getChannel() { return channel; }
    public long getCreateTime() { return createTime; }
    public long getPlayerId() { return playerId; }
    public void setPlayerId(long playerId) { this.playerId = playerId; }
    public String getAccount() { return account; }
    public void setAccount(String account) { this.account = account; }
}
