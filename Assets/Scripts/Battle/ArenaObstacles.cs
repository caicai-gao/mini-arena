// ============================================================================
// ArenaObstacles.cs —— 竞技场障碍数据（与服务端权威碰撞完全一致）+ 运行时生成
//
// 重要：本文件的 Obstacles 数组必须与服务端
//   Server/src/main/java/com/game/server/ArenaWorld.OBSTACLES
//   逐项完全一致（中心点、宽、高、类型），否则客户端看到的障碍与服务端
//   权威碰撞错位，会出现“撞到空气”或“穿过障碍”。
//
// 生成方式：不手动摆预制体，进入 Play 后由 RuntimeInitializeOnLoadMethod
//   按这份数据动态创建障碍物体，用 Tiled SpriteRenderer 按宽高铺设贴图。
// ============================================================================

using System.Collections.Generic;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>全场统一 sortingOrder 约定（数字越大越靠前）</summary>
    public static class ArenaSortingOrder
    {
        public const int Floor = -20;      // 地面
        public const int Grid = -19;       // 网格（ArenaVisual 的 GL 绘制，视觉位于地面之上）
        public const int Ring = -18;       // 地面能量光圈
        public const int Wall = -5;        // 围墙
        public const int Obstacle = 0;     // 障碍
        public const int Dust = 5;         // 环境浮尘
        public const int Afterimage = 6;   // 移动残影
        public const int Arrow = 7;        // 玩家朝向箭头
        public const int Shadow = 8;       // 角色脚下阴影
        public const int Glow = 9;         // 玩家辉光轮廓
        public const int Player = 10;      // 角色主体
        public const int Name = 20;        // 头顶昵称
        public const int Vignette = 30;    // 相机暗角（IMGUI 面板在其之上，不受遮挡）
    }

    /// <summary>单个静态障碍矩形：中心点 + 宽高 + 美术类型</summary>
    public struct Obstacle
    {
        public readonly float CenterX;
        public readonly float CenterY;
        public readonly float Width;
        public readonly float Height;
        public readonly string Type; // "rock" 或 "crate"

        public Obstacle(float centerX, float centerY, float width, float height, string type)
        {
            CenterX = centerX;
            CenterY = centerY;
            Width = width;
            Height = height;
            Type = type;
        }
    }

    /// <summary>
    /// 障碍数据表与运行时生成器。
    /// 数据与服务端 ArenaWorld.OBSTACLES 一一对应（顺序、数值、类型均一致）。
    /// </summary>
    public static class ArenaObstacles
    {
        // 与服务端 ArenaWorld.OBSTACLES 完全一致：中心 x/y、宽、高、类型
        public static readonly Obstacle[] Obstacles =
        {
            new Obstacle( 0f,  0f, 4f, 2f, "crate"),
            new Obstacle(-8f,  6f, 2f, 2f, "rock"),
            new Obstacle( 8f, -6f, 2f, 2f, "rock"),
            new Obstacle( 6f,  8f, 2f, 4f, "crate"),
            new Obstacle(-6f, -8f, 2f, 4f, "rock"),
        };

        /// <summary>只读访问障碍数据，供其它系统（如调试、AI）查询</summary>
        public static IReadOnlyList<Obstacle> Data => Obstacles;

        private const string RootName = "ArenaObstacles";
        private const string RockSpritePath = "Art/obstacle_rock";
        private const string CrateSpritePath = "Art/obstacle_crate";

        /// <summary>场景加载后自动生成障碍，无需在场景中手动摆放预制体</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void AutoBuild()
        {
            // 防止重复生成（例如场景切换后再次触发）
            if (GameObject.Find(RootName) != null) return;

            GameObject root = new GameObject(RootName);

            for (int i = 0; i < Obstacles.Length; i++)
            {
                BuildOne(root.transform, Obstacles[i], i);
            }
        }

        private static void BuildOne(Transform parent, Obstacle o, int index)
        {
            string path = o.Type == "rock" ? RockSpritePath : CrateSpritePath;
            Sprite sprite = Resources.Load<Sprite>(path);
            if (sprite == null)
            {
                Debug.LogWarning($"[ArenaObstacles] 未找到障碍贴图 {path}，跳过障碍 {index}");
                return;
            }

            GameObject go = new GameObject($"Obstacle_{index}_{o.Type}");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(o.CenterX, o.CenterY, 0f);
            go.transform.localScale = Vector3.one;

            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.drawMode = SpriteDrawMode.Tiled; // 按矩形宽高平铺
            sr.size = new Vector2(o.Width, o.Height);
            sr.color = Color.white;
            sr.sortingOrder = ArenaSortingOrder.Obstacle;
        }
    }
}
