// ============================================================================
// ClassConfigView.cs —— 客户端职业展示配置（与服务端 ClassConfig 数值一致）
// 集中管理职业名、技能名、冷却，避免散落 if。
// ============================================================================

namespace Game.Battle
{
    public static class ClassConfigView
    {
        public struct Spec
        {
            public int ClassId;
            public string Name;
            public string SkillName;
            public float LightCd;
            public float HeavyCd;
            public float DashCd;
            public float SkillCd;
            public bool LightRanged;
            public int MaxHp;

            public float CdOf(int slot)
            {
                switch (slot)
                {
                    case 1: return LightCd;
                    case 2: return HeavyCd;
                    case 3: return DashCd;
                    case 4: return SkillCd;
                    default: return 0f;
                }
            }
        }

        public static readonly Spec[] Specs =
        {
            new Spec(),
            // 1 战士
            new Spec { ClassId = 1, Name = "战士", SkillName = "旋风斩",
                       LightCd = 0.4f, HeavyCd = 1.2f, DashCd = 2.5f, SkillCd = 7.0f, LightRanged = false, MaxHp = 120 },
            // 2 刺客
            new Spec { ClassId = 2, Name = "刺客", SkillName = "影袭",
                       LightCd = 0.4f, HeavyCd = 1.2f, DashCd = 2.5f, SkillCd = 6.0f, LightRanged = false, MaxHp = 80 },
            // 3 法师
            new Spec { ClassId = 3, Name = "法师", SkillName = "冰环",
                       LightCd = 0.6f, HeavyCd = 1.2f, DashCd = 2.5f, SkillCd = 8.0f, LightRanged = true, MaxHp = 90 },
            // 4 坦克
            new Spec { ClassId = 4, Name = "坦克", SkillName = "护盾",
                       LightCd = 0.4f, HeavyCd = 1.2f, DashCd = 2.5f, SkillCd = 10.0f, LightRanged = false, MaxHp = 160 },
        };

        public static Spec Of(int classId)
        {
            return (classId >= 1 && classId < Specs.Length) ? Specs[classId] : Specs[1];
        }

        public static string NameOf(int classId) => Of(classId).Name;
        public static string SkillNameOf(int classId) => Of(classId).SkillName;
    }
}
