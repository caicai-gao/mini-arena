// ============================================================================
// DemoSceneBuilder.cs —— 一键生成「可直接运行」的联机演示场景（编辑器工具）
//
// 为什么需要它：
//   手接场景容易漏项（预制体没拖、组件没挂、Canvas 没建），
//   这个工具脚本会自动生成：
//     * Assets/Prefabs/Player.prefab —— 挂 PlayerEntity 的玩家预制体
//     * Assets/Scenes/BattleDemo.unity —— 相机 + 竞技场地面 + NetManager（全套组件）
//   生成后直接 Play 就能测试「登录 -> 建房 -> 加入 -> WASD 移动同步」。
//
// 用法：
//   首次打开工程后会自动生成一次；也可手动执行菜单 Tools/迷你竞技场/重新生成演示场景。
// ============================================================================

using System.IO;
using Game.Battle;
using Game.Net;
using Game.Room;
using Game.UIMgr;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Game.EditorTools
{
    public static class DemoSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/BattleDemo.unity";
        private const string PrefabDir = "Assets/Prefabs";
        private const string PrefabPath = PrefabDir + "/Player.prefab";

        [InitializeOnLoadMethod]
        private static void AutoBuildOnce()
        {
            // delayCall：等资源导入/脚本编译结束再执行，避免导入过程中改场景
            EditorApplication.delayCall += () =>
            {
                if (EditorApplication.isPlayingOrWillChangePlaymode) return;
                if (File.Exists(ScenePath)) return;   // 已生成过就不再打扰
                Build();
            };
        }

        [MenuItem("Tools/迷你竞技场/重新生成演示场景")]
        public static void Build()
        {
            EnsureFolder(PrefabDir);
            EnsureFolder("Assets/Scenes");

            GameObject prefab = BuildPlayerPrefab();

            // 用「附加场景」的方式搭建，避免覆盖用户当前正在编辑的场景
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            EditorSceneManager.SetActiveScene(scene);

            BuildArenaFloor();
            PlayerEntityManager entityManager = BuildNetManager(prefab);
            BuildCamera(entityManager);

            bool saved = EditorSceneManager.SaveScene(scene, ScenePath);
            EditorSceneManager.CloseScene(scene, true);
            AssetDatabase.Refresh();

            Debug.Log(saved
                ? $"[迷你竞技场] 演示场景已生成：{ScenePath}（打开它然后 Play 即可）"
                : $"[迷你竞技场] 演示场景保存失败：{ScenePath}");
        }

        #region 构件

        private static GameObject BuildPlayerPrefab()
        {
            GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (existing != null) return existing;

            var go = new GameObject("Player");

            var sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            sr.color = new Color(0.35f, 0.85f, 1f, 1f);
            sr.sortingOrder = 1;      // 压在地面之上
            go.transform.localScale = new Vector3(0.9f, 0.9f, 1f);

            go.AddComponent<PlayerEntity>();   // 负责快照插值表现

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabPath);
            Object.DestroyImmediate(go);       // 场景里的临时对象用完即删
            return prefab;
        }

        private static void BuildCamera(PlayerEntityManager entityManager)
        {
            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            camGo.transform.position = new Vector3(0f, 0f, -10f);

            var cam = camGo.AddComponent<Camera>();
            cam.orthographic = true;
            cam.orthographicSize = 8f;         // 视野约 16x16，跟随本地玩家移动
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.09f, 0.11f, 0.14f, 1f);
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 100f;

            camGo.AddComponent<AudioListener>();

            // 相机跟随本地玩家：避免角色走出画面导致误判“移动没同步”
            var follow = camGo.AddComponent<CameraFollow>();
            var so = new SerializedObject(follow);
            SerializedProperty targetProp = so.FindProperty("entityManager");
            if (targetProp != null)
            {
                targetProp.objectReferenceValue = entityManager;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        private static void BuildArenaFloor()
        {
            var floor = new GameObject("ArenaFloor");
            var sr = floor.AddComponent<SpriteRenderer>();
            sr.sprite = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            sr.color = new Color(0.16f, 0.18f, 0.22f, 1f);
            sr.sortingOrder = -10;
            // 服务端边界为 ±20，地面做成 40x40 与之对齐
            floor.transform.localScale = new Vector3(40f, 40f, 1f);
        }

        private static PlayerEntityManager BuildNetManager(GameObject playerPrefab)
        {
            var mgr = new GameObject("NetManager");

            // 网络层：整个场景只允许一个 NetClient
            mgr.AddComponent<NetClient>();

            // 业务层：房间
            mgr.AddComponent<RoomManager>();

            // 战斗层：输入采集 + 实体管理 + 总控（三者互相自动查找同物体组件）
            mgr.AddComponent<PlayerInput>();
            var entityManager = mgr.AddComponent<PlayerEntityManager>();
            mgr.AddComponent<BattleMoveController>();

            // 调试面板：免拖拽的联机 UI
            mgr.AddComponent<SimpleDemoPanel>();

            // 主菜单：进 Play 先显示主菜单，选模式后再触发 SimpleDemoPanel 的连接流程
            mgr.AddComponent<MainMenuUI>();

            // 给 PlayerEntityManager 指定玩家预制体（序列化私有字段，只能通过 SerializedObject 写）
            var so = new SerializedObject(entityManager);
            SerializedProperty prefabProp = so.FindProperty("playerPrefab");
            if (prefabProp != null)
            {
                prefabProp.objectReferenceValue = playerPrefab;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            // 实体父节点留空：运行时会在 NetManager 下生成玩家对象
            return entityManager;
        }

        #endregion

        #region 工具方法

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path)?.Replace('\\', '/');
            string name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, name);
        }

        #endregion
    }
}
