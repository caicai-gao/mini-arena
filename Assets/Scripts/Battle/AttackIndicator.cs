// ============================================================================
// AttackIndicator.cs —— 脚下常驻朝向扇形指示器（程序 Mesh，零资源零拖拽）
//
// 规格：
//   * 青色扇形，半径 1.6 米，张角 150°（±75°，与服务端攻击扇形一致）；
//   * alpha 0.30，sortingOrder 25（角色之下、地面之上）；
//   * 朝向变化时用 Lerp 约 15/秒平滑旋转，不瞬间跳；
//   * 按 J 且冷却就绪时：alpha 提到 0.85、放大到 1.15 倍，持续 0.12 秒后回落。
//
// 朝向来源：
//   * 本地玩家：由 PlayerInput.ClientLocalFacing（最近一次有效移动输入方向）驱动；
//   * 远端玩家 / 训练机：由连续两帧广播位置差推算，静止时保持上次朝向。
// ============================================================================

using UnityEngine;

namespace Game.Battle
{
    /// <summary>挂在玩家实体下的常驻朝向扇形：解决"看不出朝哪"的问题</summary>
    public class AttackIndicator : MonoBehaviour
    {
        public const float Radius = 1.6f;              // 指示器半径（米）
        public const float HalfAngleDeg = 75f;         // 半张角（总 150°）
        private const float BaseAlpha = 0.30f;
        private const float AttackAlpha = 0.85f;
        private const float AttackScale = 1.15f;
        private const float AttackFlashDuration = 0.12f;
        private const float SmoothTurnSpeed = 15f;     // 约 15/秒平滑旋转

        private SpriteRenderer sr;
        private float currentAngleDeg;                 // 当前显示角度（度）
        private float targetAngleDeg;                  // 目标角度（度）
        private float flashTimer;
        private bool hasInitialAngle;
        private bool charging;                         // 蓄力中（按住 J 超过 0.18s）：变黄并微微收缩
        private float windupTimer;                     // 重击前摇 0.25s 倒计时弧

        private static Sprite cachedSectorSprite;

        private void Awake()
        {
            Setup();
        }

        private void Setup()
        {
            if (sr != null) return;
            sr = GetComponent<SpriteRenderer>();
            if (sr == null) sr = gameObject.AddComponent<SpriteRenderer>();
            sr.sprite = GetSectorSprite();
            sr.color = new Color(0.35f, 1f, 1f, BaseAlpha);
            sr.sortingOrder = 25;
            // 扇形 sprite 的 PPU=1，尺寸 = 直径 2*Radius，于是局部 scale=1 即半径 Radius
            transform.localPosition = new Vector3(0f, 0f, 0.01f); // 贴近地面、在角色之下
            transform.localScale = Vector3.one;
        }

        /// <summary>设置目标朝向（弧度）；首次立即对齐，之后平滑旋转</summary>
        public void SetFacing(float facingRad)
        {
            Setup();
            // 扇形 Mesh 的对称轴指向 +X，因此旋转角 = facing 弧度转角度
            float deg = NormalizeAngle(facingRad * Mathf.Rad2Deg);
            if (!hasInitialAngle)
            {
                currentAngleDeg = deg;
                hasInitialAngle = true;
            }
            targetAngleDeg = deg;
        }

        /// <summary>按 J 且冷却就绪时调用：提亮并短暂放大 0.12 秒</summary>
        public void PulseAttack()
        {
            Setup();
            flashTimer = AttackFlashDuration;
        }

        /// <summary>蓄力状态（按住 J）：指示器变黄并微微收缩</summary>
        public void SetCharging(bool value)
        {
            charging = value;
        }

        /// <summary>重击前摇 0.25 秒：脚下显示倒计时弧（黄色高亮收缩）</summary>
        public void StartHeavyWindup(float duration)
        {
            Setup();
            windupTimer = duration;
        }

        private void Update()
        {
            if (sr == null) return;

            // 平滑旋转（约 15/秒），走最短角差
            float diff = NormalizeAngle(targetAngleDeg - currentAngleDeg);
            float alpha = 1f - Mathf.Exp(-SmoothTurnSpeed * Time.deltaTime);
            currentAngleDeg = NormalizeAngle(currentAngleDeg + diff * alpha);
            transform.localRotation = Quaternion.Euler(0f, 0f, currentAngleDeg);

            if (flashTimer > 0f) flashTimer -= Time.deltaTime;
            if (windupTimer > 0f) windupTimer -= Time.deltaTime;
            float t = Mathf.Clamp01(flashTimer / AttackFlashDuration);
            float a = Mathf.Lerp(BaseAlpha, AttackAlpha, t);
            float s = Mathf.Lerp(1f, AttackScale, t);

            Color col = new Color(0.35f, 1f, 1f, a);
            // 蓄力 / 重击前摇：变黄并微微收缩，前摇倒计时随进度收缩
            if (charging || windupTimer > 0f)
            {
                col = new Color(1f, 0.8f, 0.2f, 0.75f);
                s = windupTimer > 0f ? Mathf.Lerp(0.82f, 1.0f, Mathf.Clamp01(1f - windupTimer / 0.25f)) : 0.9f;
            }
            sr.color = col;
            transform.localScale = new Vector3(s, s, 1f);
        }

        private static float NormalizeAngle(float deg)
        {
            while (deg > 180f) deg -= 360f;
            while (deg < -180f) deg += 360f;
            return deg;
        }

        /// <summary>
        /// 程序生成半径 Radius、总张角 150° 的扇形纹理（指向 +X，圆心在贴图中心）。
        /// PPU=1，纹理尺寸 2*Radius 像素，于是 Sprite 世界尺寸正好 2*Radius × 2*Radius。
        /// </summary>
        private static Sprite GetSectorSprite()
        {
            if (cachedSectorSprite != null) return cachedSectorSprite;

            // 128x128 高分辨率纹理，PPU = size/(2*Radius) 使世界尺寸精确等于 2*Radius 米
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = size * 0.5f;
            float pxPerMeter = size / (2f * Radius);
            float half = HalfAngleDeg * Mathf.Deg2Rad;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - center) / pxPerMeter; // 米
                    float dy = (y + 0.5f - center) / pxPerMeter;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx); // -π ~ π，0 指向 +X
                    // 扇形内：半径 <= Radius 且 |角度| <= 75°；边缘略柔化
                    bool inside = r <= Radius && Mathf.Abs(ang) <= half;
                    float edge = Mathf.Clamp01((Radius - r) * 0.5f); // 外缘轻微渐隐
                    pixels[y * size + x] = inside
                        ? new Color(1f, 1f, 1f, Mathf.Lerp(0.6f, 1f, edge))
                        : new Color(0f, 0f, 0f, 0f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            cachedSectorSprite = Sprite.Create(tex, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), pxPerMeter);
            return cachedSectorSprite;
        }
    }
}
