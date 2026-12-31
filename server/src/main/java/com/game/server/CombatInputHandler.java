package com.game.server;

import com.game.protocol.GameProto;
import io.netty.channel.ChannelHandlerContext;
import io.netty.channel.ChannelInboundHandlerAdapter;

/**
 * 战斗输入处理器：只拦截 AttackReq / RespawnReq，其余消息透传给后续处理器。
 *
 * 安全要点：AttackReq 携带的 player_id 必须与当前连接会话的 playerId 一致，
 * 防止客户端伪造他人身份发起攻击；命中与扣血全部交由 ArenaWorld 在 tick 线程裁决。
 */
public class CombatInputHandler extends ChannelInboundHandlerAdapter {

    @Override
    public void channelRead(ChannelHandlerContext ctx, Object msg) throws Exception {
        if (msg instanceof GameProto.Packet) {
            GameProto.Packet packet = (GameProto.Packet) msg;
            GameProto.Packet.BodyCase body = packet.getBodyCase();
            if (body == GameProto.Packet.BodyCase.ATTACK_REQ) {
                Session session = SessionManager.getInstance().getSession(ctx.channel());
                GameProto.AttackReq req = packet.getAttackReq();
                // 校验身份：请求里的 player_id 必须与会话绑定一致
                if (session != null && session.getPlayerId() > 0
                        && req.getPlayerId() == session.getPlayerId()) {
                    ArenaWorld.getInstance().onAttack(
                            session.getPlayerId(), req.getFacing(), req.getAttackType());
                } else {
                    System.out.println("[战斗] 忽略非法攻击请求：playerId 与会话不匹配");
                }
                return; // 已消费
            }
            if (body == GameProto.Packet.BodyCase.SKILL_REQ) {
                Session session = SessionManager.getInstance().getSession(ctx.channel());
                GameProto.SkillReq req = packet.getSkillReq();
                if (session != null && session.getPlayerId() > 0
                        && req.getPlayerId() == session.getPlayerId()) {
                    ArenaWorld.getInstance().onSkill(
                            session.getPlayerId(), req.getSkillId(), req.getFacing());
                } else {
                    System.out.println("[战斗] 忽略非法技能请求：playerId 与会话不匹配");
                }
                return;
            }
            if (body == GameProto.Packet.BodyCase.CLASS_SELECT_REQ) {
                Session session = SessionManager.getInstance().getSession(ctx.channel());
                GameProto.ClassSelectReq req = packet.getClassSelectReq();
                if (session != null && session.getPlayerId() > 0
                        && req.getPlayerId() == session.getPlayerId()) {
                    ArenaWorld.getInstance().onClassSelect(session.getPlayerId(), req.getClassId());
                }
                return;
            }
            if (body == GameProto.Packet.BodyCase.RESPAWN_REQ) {
                // 本轮复活由服务端 2.5 秒后自动完成，客户端请求仅作预留
                return;
            }
        }
        ctx.fireChannelRead(msg);
    }
}
