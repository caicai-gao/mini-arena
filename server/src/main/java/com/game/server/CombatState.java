package com.game.server;

import java.util.ArrayList;
import java.util.List;

/**
 * 单个玩家的战斗状态（服务端权威）。
 * 仅在 GameTickLoop 的单一 tick 线程中读写（攻击请求由 IO 线程转成待处理队列再进 tick），
 * 因此无需加锁。
 */
public class CombatState {
    public static final int MAX_HP = 100;
    public static final int ATTACK_DAMAGE = 25;
    public static final long ATTACK_COOLDOWN_MS = 400L;
    public static final long RESPAWN_DELAY_MS = 2500L;

    public int hp = MAX_HP;
    public int maxHp = MAX_HP;
    public boolean alive = true;
    public int score = 0;
    public long lastAttackMs = -ATTACK_COOLDOWN_MS; // 轻击冷却（兼容旧引用）
    public long respawnAtMs = -1L;                  // 死亡后的计划复活时刻（毫秒）
    public boolean pendingRespawn = false;          // 是否已排入自动复活

    public int classId = ClassConfig.CLASS_WARRIOR; // 职业 ID：1=战士 2=刺客 3=法师 4=坦克
    // 按攻击分型独立冷却：index 1=轻击 2=重击 3=突进，初始值保证首击立即可用
    public final long[] lastAttackByType = new long[] { 0L, -100000L, -100000L, -100000L };
    public long lastSkillMs = -100000L;             // 技能冷却
    public long shieldUntilMs = -1L;                // 坦克护盾免疫截止时刻
    public long slowUntilMs = -1L;                  // 减速截止时刻（复用 buff_flags bit3）
    public float slowMult = 1.0f;                   // 减速后的速度倍率

    // 该玩家持有的 buff 列表（20Hz tick 统一递减，到期移除）
    public final List<BuffState> buffs = new ArrayList<>();
    public int nextBuffId = 1;
    public float regenRemainder = 0f; // 回血小数余量，避免每 tick 0.25 被四舍五入成 0

    // ---- 第 22 轮：抢金币 + 3 分钟计分赛（全部服务端权威，仅 tick 线程读写） ----
    public int coinScore = 0;          // 金币分（捡金币 + 抢来的，可被抢走）
    public int killScore = 0;          // 击杀分（含连杀倍数，结算后不可被抢）
    public int kills = 0;              // 本局击杀数
    public int deaths = 0;             // 本局死亡数
    public int streak = 0;             // 当前连杀数（2 秒内连续击杀累加）
    public long lastKillMs = -100000L; // 上次击杀时刻，用于 2000ms 连杀窗口

    /** 第 22 轮：总积分 = 金币分 + 击杀分，排行榜排序依据 */
    public int totalScore() { return coinScore + killScore; }

    /** 第 22 轮：加金币分 */
    public void addCoinScore(int delta) { coinScore += delta; }

    /** 第 22 轮：加击杀分 */
    public void addKillScore(int delta) { killScore += delta; }

    /** 第 22 轮：死亡计数 +1 */
    public void onDeath() { deaths++; }

    /** 第 22 轮：新一局重置计分、血量、buff 与全部冷却 */
    public void resetForNewRound() {
        coinScore = 0;
        killScore = 0;
        kills = 0;
        deaths = 0;
        streak = 0;
        lastKillMs = -100000L;
        score = 0;
        hp = maxHp;
        alive = true;
        pendingRespawn = false;
        respawnAtMs = -1L;
        buffs.clear();
        regenRemainder = 0f;
        lastAttackMs = -ATTACK_COOLDOWN_MS;
        for (int i = 0; i < lastAttackByType.length; i++) lastAttackByType[i] = -100000L;
        lastSkillMs = -100000L;
        shieldUntilMs = -1L;
        slowUntilMs = -1L;
        slowMult = 1.0f;
    }

    /** 添加或刷新同类 buff（同 type 刷新时长，避免无限叠加） */
    public void addOrRefreshBuff(int type, float value, long durationMs) {
        for (BuffState b : buffs) {
            if (b.type == type) {
                b.remainMs = durationMs; // 重复占领刷新时长
                return;
            }
        }
        buffs.add(new BuffState(nextBuffId++, type, value, durationMs));
    }

    /** 按位掩码汇总当前生效的 buff 类型（含服务端维护的减速 bit3） */
    public int buffFlags(long nowMs) {
        int flags = 0;
        for (BuffState b : buffs) flags |= b.type;
        if (nowMs < slowUntilMs) flags |= 8; // bit3 减速
        return flags;
    }

    public boolean hasBuff(int type) {
        return type == 8 ? slowUntilMs > System.currentTimeMillis()
                         : (buffFlags(System.currentTimeMillis()) & type) != 0;
    }

    /** 施加减速（复用 buff_flags bit3，持续时间由服务端维护） */
    public void applySlow(float mult, long durationMs) {
        slowMult = mult;
        slowUntilMs = System.currentTimeMillis() + durationMs;
    }

    public boolean isShielded(long nowMs) { return nowMs < shieldUntilMs; }

    /** 当前移动速度倍率：减速 bit3 与占点移速 bit0 叠乘 */
    public float speedMultiplier(long nowMs) {
        float m = 1.0f;
        if (hasBuff(BuffState.BUFF_SPEED)) m *= 1.4f;
        if (nowMs < slowUntilMs) m *= slowMult;
        return m;
    }

    /** 20Hz tick 递减 buff 时长并返回到期移除的数量 */
    public int tickBuffs(long dtMs) {
        int removed = 0;
        for (int i = buffs.size() - 1; i >= 0; i--) {
            BuffState b = buffs.get(i);
            b.remainMs -= dtMs;
            if (b.remainMs <= 0) {
                buffs.remove(i);
                removed++;
            }
        }
        return removed;
    }
}
