// ============================================================================
// CameraFollow.cs —— 相机跟随本地玩家（2D 俯视角）
//
// 为什么需要：
//   竞技场是 ±20 的方形场地，而相机一次只能看到 ±12 左右，
//   不跟随就会出现「按了 WASD 但角色跑出画面」的错觉，误以为同步没生效。
//
// 实现要点：
//   * 只跟随本地玩家实体（PlayerEntityManager.LocalEntity），不跟别人；
//   * LateUpdate 里跟随，保证在实体插值之后取值，相机不会抖；
//   * 位置做指数平滑（与帧率无关）+ 竞技场边界钳制，避免看到场地外的空白。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>相机跟随本地玩家，挂在 Main Camera 上</summary>
    public class CameraFollow : MonoBehaviour
    {
        [Header("依赖")]
        [Tooltip("留空则从场景中自动查找")]
        [SerializeField] private PlayerEntityManager entityManager;

        [Header("跟随参数")]
        [Tooltip("相机高度（2D 俯视角保持 -10）")]
        [SerializeField] private float cameraZ = -10f;
        [Tooltip("跟随平滑时间（秒），0.15 秒追上目标，避免生硬跳动")]
        [SerializeField] private float smoothTime = 0.15f;
        [Tooltip("相机可移动的边界，与服务端竞技场半边长一致")]
        [SerializeField] private float arenaHalfSize = 20f;

        private void Awake()
        {
            if (entityManager == null)
            {
                entityManager = FindObjectOfType<PlayerEntityManager>();
            }
        }

        private void LateUpdate()
        {
            if (entityManager == null) return;

            PlayerEntity local = entityManager.LocalEntity;
            if (local == null) return; // 还没进入房间/还没收到自己的位置广播

            Vector3 targetPos = local.transform.position;
            targetPos.x = Mathf.Clamp(targetPos.x, -arenaHalfSize, arenaHalfSize);
            targetPos.y = Mathf.Clamp(targetPos.y, -arenaHalfSize, arenaHalfSize);
            targetPos.z = cameraZ;

            // 与帧率无关的指数平滑，约 smoothTime 秒追上目标
            float alpha = 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.001f, smoothTime));
            transform.position = Vector3.Lerp(transform.position, targetPos, alpha);
            // 再钳制一次，保证相机本身不会越过 ±20 场地
            Vector3 p = transform.position;
            p.x = Mathf.Clamp(p.x, -arenaHalfSize, arenaHalfSize);
            p.y = Mathf.Clamp(p.y, -arenaHalfSize, arenaHalfSize);
            transform.position = p;
        }
    }
}
