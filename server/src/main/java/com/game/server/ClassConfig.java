package com.game.server;

/**
 * 四职业配置表（服务端权威，集中配置，避免判定逻辑散落在 if 里）。
 * 第 12 轮：1=战士 2=刺客 3=法师 4=坦克。
 */
public final class ClassConfig {
    public static final int CLASS_WARRIOR = 1;
    public static final int CLASS_ASSASSIN = 2;
    public static final int CLASS_MAGE = 3;
    public static final int CLASS_TANK = 4;

    /** 单个职业的全部数值 */
    public static final class Spec {
        public final int classId;
        public final String name;
        public final int maxHp;
        public final float moveSpeed;
        public final float damageTakenMult; // 受伤倍率（坦克 0.7）

        // 轻击
        public final int lightDamage;
        public final float lightRange;
        public final float lightHalfAngleDeg;
        public final long lightCooldownMs;
        public final boolean lightRanged;   // 法师为远程射线

        // 重击
        public final int heavyDamage;
        public final float heavyRange;
        public final float heavyHalfAngleDeg;
        public final long heavyCooldownMs;
        public final long heavyWindupMs;
        public final boolean heavyRanged;   // 法师冰锥为远程

        // 突进
        public final int dashDamage;
        public final float dashDistance;
        public final long dashCooldownMs;

        // K 技能
        public final int skillId;
        public final String skillName;
        public final long skillCooldownMs;
        public final float skillRadius;     // 圆形 AOE 半径
        public final int skillDamage;
        public final float skillSlowValue;  // 减速后的速度倍率（0.7 / 0.6），0 表示无减速
        public final long skillSlowMs;
        public final boolean skillIsShield; // 坦克护盾
        public final long skillShieldMs;
        public final boolean skillIsBlink;  // 刺客影袭（闪现）

        Spec(int classId, String name, int maxHp, float moveSpeed, float damageTakenMult,
             int lightDamage, float lightRange, float lightHalfAngleDeg, long lightCooldownMs, boolean lightRanged,
             int heavyDamage, float heavyRange, float heavyHalfAngleDeg, long heavyCooldownMs, long heavyWindupMs, boolean heavyRanged,
             int dashDamage, float dashDistance, long dashCooldownMs,
             int skillId, String skillName, long skillCooldownMs, float skillRadius, int skillDamage,
             float skillSlowValue, long skillSlowMs, boolean skillIsShield, long skillShieldMs, boolean skillIsBlink) {
            this.classId = classId; this.name = name; this.maxHp = maxHp;
            this.moveSpeed = moveSpeed; this.damageTakenMult = damageTakenMult;
            this.lightDamage = lightDamage; this.lightRange = lightRange;
            this.lightHalfAngleDeg = lightHalfAngleDeg; this.lightCooldownMs = lightCooldownMs; this.lightRanged = lightRanged;
            this.heavyDamage = heavyDamage; this.heavyRange = heavyRange;
            this.heavyHalfAngleDeg = heavyHalfAngleDeg; this.heavyCooldownMs = heavyCooldownMs;
            this.heavyWindupMs = heavyWindupMs; this.heavyRanged = heavyRanged;
            this.dashDamage = dashDamage; this.dashDistance = dashDistance; this.dashCooldownMs = dashCooldownMs;
            this.skillId = skillId; this.skillName = skillName; this.skillCooldownMs = skillCooldownMs;
            this.skillRadius = skillRadius; this.skillDamage = skillDamage;
            this.skillSlowValue = skillSlowValue; this.skillSlowMs = skillSlowMs;
            this.skillIsShield = skillIsShield; this.skillShieldMs = skillShieldMs; this.skillIsBlink = skillIsBlink;
        }
    }

    public static final Spec[] SPECS = {
        null, // 下标 0 占位
        // 1 战士：HP120 移速6.0 轻30 重50(前摇0.30) 突进18/3m K旋风斩(半径2.8 伤45 CD7s)
        new Spec(CLASS_WARRIOR, "战士", 120, 6.0f, 1.0f,
                 30, 2.4f, 75f, 400L, false,
                 50, 2.6f, 35f, 1200L, 300L, false,
                 18, 3.0f, 2500L,
                 1, "旋风斩", 7000L, 2.8f, 45, 0f, 0L, false, 0L, false),
        // 2 刺客：HP80 移速7.2 轻22(背后×1.6=35) 重40 突进20/4m K影袭(闪现3.5m 落地1.8m伤35 CD6s)
        new Spec(CLASS_ASSASSIN, "刺客", 80, 7.2f, 1.0f,
                 22, 2.4f, 75f, 400L, false,
                 40, 2.6f, 35f, 1200L, 250L, false,
                 20, 4.0f, 2500L,
                 1, "影袭", 6000L, 1.8f, 35, 0f, 0L, false, 0L, true),
        // 3 法师：HP90 移速5.6 轻20远程射线8m(CD0.6) 重35冰锥远程8m减速30%3s 突进后跃2.5m无伤 K冰环(半径3.2 伤25 减速40%3s CD8s)
        new Spec(CLASS_MAGE, "法师", 90, 5.6f, 1.0f,
                 20, 8.0f, 8f, 600L, true,
                 35, 8.0f, 8f, 1200L, 250L, true,
                 0, 2.5f, 2500L,
                 1, "冰环", 8000L, 3.2f, 25, 0.6f, 3000L, false, 0L, false),
        // 4 坦克：HP160 移速5.0 受伤×0.7 轻20 重40 突进12/2m K护盾(2s免疫 CD10s)
        new Spec(CLASS_TANK, "坦克", 160, 5.0f, 0.7f,
                 20, 2.4f, 75f, 400L, false,
                 40, 2.6f, 35f, 1200L, 250L, false,
                 12, 2.0f, 2500L,
                 1, "护盾", 10000L, 0f, 0, 0f, 0L, true, 2000L, false),
    };

    private ClassConfig() { }

    public static Spec of(int classId) {
        if (classId < 1 || classId >= SPECS.length) return SPECS[CLASS_WARRIOR];
        return SPECS[classId];
    }

    public static String nameOf(int classId) { return of(classId).name; }
}
