// ============================================================================
// ArtImporter.cs —— 美术贴图统一导入规则（Editor 专用）
//
// 目的：
//   * 保证 Assets/Resources/Art/ 下的 PNG 全部以 Single Sprite 导入，
//     且 PPU=100（100x100 的图正好对应 1x1 米），Resources.Load<Sprite> 可直接取到；
//   * 关闭 mipmap、开启 alpha 透明、双线性过滤，保证 2D 像素边缘清晰；
//   * 脚本就绪后对已存在的贴图强制重导入一次，让先前导入的旧贴图也立刻生效。
// ============================================================================

using UnityEditor;
using UnityEngine;

namespace Game.EditorTools
{
    /// <summary>对 Resources/Art/ 下的贴图强制应用统一的 Sprite 导入设置</summary>
    public class ArtImporter : AssetPostprocessor
    {
        private const string ArtPathToken = "Resources/Art/";
        private const string ReimportFlag = "ArtImporter.Reimported";

        /// <summary>贴图导入前回调：按路径匹配并强制设置 Sprite 导入参数</summary>
        private void OnPreprocessTexture()
        {
            if (string.IsNullOrEmpty(assetPath) || !assetPath.Contains(ArtPathToken)) return;

            TextureImporter importer = assetImporter as TextureImporter;
            if (importer == null) return;

            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.spritePixelsPerUnit = 100f; // 100px -> 1 米，与 1 米格子对齐
            importer.filterMode = FilterMode.Bilinear;
            importer.mipmapEnabled = false;
            importer.alphaIsTransparency = true;

            // Tiled 平铺需要 FullRect（序列化值 0），避免地砖/围墙出现平铺警告
            SerializedObject so = new SerializedObject(importer);
            SerializedProperty meshType = so.FindProperty("m_SpriteMeshType");
            if (meshType != null)
            {
                meshType.intValue = 0; // 0 = FullRect, 1 = Tight
                so.ApplyModifiedPropertiesWithoutUndo();
            }
        }

        /// <summary>
        /// 脚本编译/加载完成后触发一次重新导入，使已存在的旧贴图也应用上面的规则。
        /// 用 SessionState 保证同一编辑器会话内只执行一次，避免每次重编译都反复导入。
        /// </summary>
        [InitializeOnLoadMethod]
        private static void ReimportExistingArt()
        {
            if (SessionState.GetBool(ReimportFlag, false)) return;
            SessionState.SetBool(ReimportFlag, true);

            // delayCall 等待资源数据库就绪，避免在导入流程中重入
            EditorApplication.delayCall += () =>
            {
                string[] guids = AssetDatabase.FindAssets("t:Texture2D", new[] { "Assets/Resources/Art" });
                int count = 0;
                foreach (string guid in guids)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if (path.Contains(ArtPathToken))
                    {
                        AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
                        count++;
                    }
                }
                AssetDatabase.Refresh();
                Debug.Log($"[ArtImporter] 已按 Sprite 规则重新导入 {count} 张美术贴图");
            };
        }
    }
}
