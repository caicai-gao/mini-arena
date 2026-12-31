// ============================================================================
// FxPlayer.cs —— 战斗特效播放工具（对象池，按时回收）
//
// 对外暴露：
//   * PlaySlash(Vector3 pos, float facingRad) —— 青色挥砍弧，半径严格等于服务端射程 2.4 米，
//     张角 ±75°（150°），以玩家圆心为圆心，沿 facingRad 方向，与服务端判定扇形对齐；
//   * PlayHit(Vector3 pos)                     —— 橙青爆炸火花 fx_hit
//
// 实现方式：
//   * 挥砍弧用程序生成的扇形弧 Sprite（PPU=1，直径=2*2.4=4.8 米），保证半径精确；
//   * 每种特效各维护一个 GameObject 对象池，播放时取出、结束时归还并隐藏，杜绝泄漏；
//   * 纯 Unity 内置 API + Resources/Art 贴图，无需外部包。
// ============================================================================

using System.Collections.Generic;
using UnityEngine;

namespace Game.Battle
{
    /// <summary>战斗特效播放静态工具（对象池，按时回收）</summary>
    public static class FxPlayer
    {
        public const float SlashRadius = 2.4f;             // 与服务端 ArenaWorld.ATTACK_RANGE 一致
        public const float SlashHalfAngleDeg = 75f;        // 与服务端 ±75° 扇形一致
        private const float Duration = 0.25f;              // 0.25 秒肉眼可见
        private const float ScaleFrom = 1.0f;              // 半径即 2.4 米，不额外缩放破坏对齐
        private const float ScaleTo = 1.02f;
        private const float SlashStartAlpha = 0.9f;
        private const int InitialPoolSize = 8;

        private const string HitPath = "Art/fx_hit";

        // 按贴图路径分池，避免每次播放 Instantiate/Destroy
        private static readonly Dictionary<string, Queue<GameObject>> pools =
            new Dictionary<string, Queue<GameObject>>();
        private static readonly Dictionary<string, Sprite> sprites =
            new Dictionary<string, Sprite>();

        public const float HeavySlashRadius = 2.6f;        // 与服务端 HEAVY_RANGE 一致
        public const float HeavyHalfAngleDeg = 35f;        // 与服务端 ±35° 一致
        public const float SkillRiftRadius = 2.6f;         // 与服务端 SKILL_RIFT_RADIUS 一致

        private static Sprite cachedSlashSprite;
        private static Sprite cachedHeavySprite;
        private static Sprite cachedRingSprite;

        /// <summary>播放轻击青色挥砍弧：半径 2.4 米、张角 150°、以玩家为圆心、沿 facingRad</summary>
        public static void PlaySlash(Vector3 pos, float facingRad)
        {
            if (cachedSlashSprite == null) cachedSlashSprite = BuildArcSprite(SlashRadius, SlashHalfAngleDeg, 0.55f);
            Play("SlashArc", cachedSlashSprite, pos, facingRad * Mathf.Rad2Deg,
                 new Color(0.45f, 1f, 1f, SlashStartAlpha), 25, 1.0f, 1.02f, Duration);
        }

        /// <summary>播放重击红色挥砍：半径 2.6 米、±35°、更强更亮（结算瞬间调用）</summary>
        public static void PlayHeavySlash(Vector3 pos, float facingRad)
        {
            if (cachedHeavySprite == null) cachedHeavySprite = BuildArcSprite(HeavySlashRadius, HeavyHalfAngleDeg, 0.9f);
            Play("HeavySlash", cachedHeavySprite, pos, facingRad * Mathf.Rad2Deg,
                 new Color(1f, 0.28f, 0.22f, 0.95f), 26, 1.0f, 1.08f, 0.3f);
        }

        /// <summary>播放训练机挥砍前摇：0.35 秒橙红警示弧，由小放大蓄力，随后服务端结算伤害</summary>
        public static void PlayBotWindup(Vector3 pos, float facingRad, float duration = 0.35f)
        {
            if (cachedHeavySprite == null) cachedHeavySprite = BuildArcSprite(HeavySlashRadius, HeavyHalfAngleDeg, 0.9f);
            Play("BotWindup", cachedHeavySprite, pos, facingRad * Mathf.Rad2Deg,
                 new Color(1f, 0.45f, 0.15f, 0.60f), 25, 0.55f, 1.0f, Mathf.Max(0.1f, duration));
        }

        /// <summary>播放突进拖影：沿 facing 拉长的半透明残影</summary>
        public static void PlayDashTrail(Vector3 pos, float facingRad)
        {
            if (cachedHeavySprite == null) cachedHeavySprite = BuildArcSprite(HeavySlashRadius, HeavyHalfAngleDeg, 0.9f);
            Play("DashTrail", cachedHeavySprite, pos, facingRad * Mathf.Rad2Deg,
                 new Color(0.35f, 0.9f, 1f, 0.45f), 6, 0.6f, 1.1f, 0.28f);
        }

        /// <summary>播放 K 技能冲击波：从中心扩散到指定半径（与服务端判定一致）</summary>
        public static void PlaySkillRift(Vector3 pos, float radius = SkillRiftRadius)
        {
            if (cachedRingSprite == null) cachedRingSprite = BuildRingSprite();
            float scale = radius / SkillRiftRadius; // ring 基准直径 2*SkillRiftRadius
            Play("SkillRift", cachedRingSprite, pos, 0f,
                 new Color(0.35f, 1f, 1f, 0.9f), 24, 0.15f * scale, 1.0f * scale, 0.4f);
        }

        /// <summary>播放法师轻击细光线：从起点到实际命中终点（长度=实际命中距离，不固定 8m）</summary>
        public static void PlayMageBeam(Vector3 from, Vector3 to)
        {
            Vector3 dir = to - from;
            float len = dir.magnitude;
            if (len < 0.01f) return;
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            Vector3 mid = (from + to) * 0.5f;
            PlayBeam("MageBeam", mid, angle, len, 0.06f,
                     new Color(0.45f, 1f, 1f, 0.9f), 24, 0.18f);
        }

        /// <summary>播放法师冰锥淡蓝轨迹：从起点到实际命中终点</summary>
        public static void PlayIceShard(Vector3 from, Vector3 to)
        {
            Vector3 dir = to - from;
            float len = dir.magnitude;
            if (len < 0.01f) return;
            float angle = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg;
            Vector3 mid = (from + to) * 0.5f;
            PlayBeam("IceShard", mid, angle, len, 0.16f,
                     new Color(0.55f, 0.85f, 1f, 0.95f), 24, 0.3f);
        }

        private static Sprite cachedPixel;

        private static Sprite GetPixelSprite()
        {
            if (cachedPixel != null) return cachedPixel;
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, Color.white);
            tex.Apply();
            cachedPixel = Sprite.Create(tex, new Rect(0f, 0f, 1f, 1f), new Vector2(0.5f, 0.5f), 1f);
            return cachedPixel;
        }

        /// <summary>播放命中爆炸火花</summary>
        public static void PlayHit(Vector3 pos)
        {
            if (!sprites.ContainsKey(HitPath)) sprites[HitPath] = Resources.Load<Sprite>(HitPath);
            Sprite hit = sprites[HitPath];
            if (hit == null)
            {
                Debug.LogWarning("[FxPlayer] 未找到特效贴图 " + HitPath);
                return;
            }
            Play(HitPath, hit, pos, 0f, new Color(1f, 0.85f, 0.55f, 1f), 21, 1.0f, 1.0f, Duration);
        }

        private static void Play(string key, Sprite sprite, Vector3 pos, float angleDeg,
                                 Color startColor, int order, float scaleFrom, float scaleTo, float duration)
        {
            if (!pools.ContainsKey(key))
            {
                pools[key] = new Queue<GameObject>();
                for (int i = 0; i < InitialPoolSize; i++)
                {
                    pools[key].Enqueue(CreateFxObject(key, sprite, order));
                }
            }

            GameObject go = pools[key].Count > 0
                ? pools[key].Dequeue()
                : CreateFxObject(key, sprite, order);

            go.transform.position = pos; // 玩家圆心，绝不偏移
            go.transform.rotation = Quaternion.Euler(0f, 0f, angleDeg);
            go.SetActive(true);

            FxEffect fx = go.GetComponent<FxEffect>();
            fx.Play(key, duration, scaleFrom, scaleTo, startColor);
        }

        /// <summary>播放一条从起点到终点的细长光束（X=长度、Y=粗细，非等比）</summary>
        private static void PlayBeam(string key, Vector3 mid, float angleDeg, float length, float thickness,
                                     Color startColor, int order, float duration)
        {
            if (!pools.ContainsKey(key))
            {
                pools[key] = new Queue<GameObject>();
                for (int i = 0; i < InitialPoolSize; i++)
                    pools[key].Enqueue(CreateFxObject(key, GetPixelSprite(), order));
            }
            GameObject go = pools[key].Count > 0 ? pools[key].Dequeue() : CreateFxObject(key, GetPixelSprite(), order);
            go.transform.position = mid;
            go.transform.rotation = Quaternion.Euler(0f, 0f, angleDeg);
            go.transform.localScale = new Vector3(length, thickness, 1f);
            go.SetActive(true);
            FxEffect fx = go.GetComponent<FxEffect>();
            fx.Play(key, duration, 1f, 1f, startColor, new Vector3(length, thickness, 1f));
        }

        /// <summary>播放结束后归还对象池</summary>
        internal static void Recycle(string key, GameObject go)
        {
            go.SetActive(false);
            if (pools.TryGetValue(key, out Queue<GameObject> pool))
            {
                pool.Enqueue(go);
            }
            else
            {
                Object.Destroy(go); // 兜底：池不存在时直接销毁，避免泄漏
            }
        }

        private static GameObject CreateFxObject(string key, Sprite sprite, int order)
        {
            GameObject go = new GameObject("Fx_" + key);
            SpriteRenderer sr = go.AddComponent<SpriteRenderer>();
            sr.sprite = sprite;
            sr.sortingOrder = order;
            go.AddComponent<FxEffect>();
            go.SetActive(false);
            return go;
        }

        /// <summary>
        /// 程序生成半径 2.4 米、±75° 的扇形弧带 Sprite（PPU=1，直径 4.8 米）。
        /// 弧带外缘正好落在半径 2.4 米，宽度约 0.55 米，外缘亮、内缘渐隐，
        /// 因此截图上弧光恰好与判定扇形边界对齐，不超出也不短于射程。
        /// </summary>
        private static Sprite BuildArcSprite(float radius, float halfAngleDeg, float bandWidth)
        {
            // 128x128 高分辨率纹理，PPU = size/(2*radius) 使世界尺寸精确等于 2*radius 米
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = size * 0.5f;
            float pxPerMeter = size / (2f * radius);
            float half = halfAngleDeg * Mathf.Deg2Rad;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = (x + 0.5f - center) / pxPerMeter; // 米
                    float dy = (y + 0.5f - center) / pxPerMeter;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float ang = Mathf.Atan2(dy, dx); // 0 指向 +X
                    float edgeDist = radius - r; // 距外缘的距离
                    bool inside = r <= SlashRadius && edgeDist < bandWidth && Mathf.Abs(ang) <= half;
                    if (inside)
                    {
                        // 外缘最亮，向内渐隐；两端角度也轻微柔化
                        float radial = 1f - edgeDist / bandWidth;
                        float angular = Mathf.Clamp01((half - Mathf.Abs(ang)) * 6f);
                        pixels[y * size + x] = new Color(1f, 1f, 1f, radial * angular);
                    }
                    else
                    {
                        pixels[y * size + x] = new Color(0f, 0f, 0f, 0f);
                    }
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), pxPerMeter);
        }

        /// <summary>程序生成圆环冲击波 Sprite：世界直径 2*SkillRiftRadius=5.2 米</summary>
        private static Sprite BuildRingSprite()
        {
            const int size = 128;
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[size * size];
            float center = size * 0.5f;
            float pxPerMeter = size / (2f * SkillRiftRadius);
            float band = 0.35f;
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float r = Mathf.Sqrt(Mathf.Pow(x + 0.5f - center, 2) + Mathf.Pow(y + 0.5f - center, 2)) / pxPerMeter;
                    float edge = SkillRiftRadius - r;
                    if (r <= SkillRiftRadius && edge < band)
                    {
                        float a = 1f - edge / band;
                        pixels[y * size + x] = new Color(1f, 1f, 1f, a);
                    }
                    else pixels[y * size + x] = new Color(0f, 0f, 0f, 0f);
                }
            }
            tex.SetPixels(pixels);
            tex.Apply();
            return Sprite.Create(tex, new Rect(0f, 0f, size, size),
                new Vector2(0.5f, 0.5f), pxPerMeter);
        }

        /// <summary>挂在特效对象上的自管理组件：按时缩放/淡出并归还池</summary>
        private class FxEffect : MonoBehaviour
        {
            private SpriteRenderer sr;
            private string key;
            private float duration;
            private float scaleFrom;
            private float scaleTo;
            private float elapsed;
            private bool playing;
            private Color startColor;

            private Vector3 fixedScale; // 非等比固定缩放（光线），Vector3.zero 表示走等比动画

            public void Play(string assetKey, float dur, float from, float to, Color color, Vector3? fixedScaleParam = null)
            {
                if (sr == null) sr = GetComponent<SpriteRenderer>();
                key = assetKey;
                duration = dur;
                scaleFrom = from;
                scaleTo = to;
                startColor = color;
                fixedScale = fixedScaleParam ?? Vector3.zero;
                elapsed = 0f;
                playing = true;
                Apply(0f);
            }

            private void Update()
            {
                if (!playing) return;
                elapsed += Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                Apply(t);
                if (t >= 1f)
                {
                    playing = false;
                    FxPlayer.Recycle(key, gameObject);
                }
            }

            private void Apply(float t)
            {
                if (fixedScale != Vector3.zero)
                    transform.localScale = fixedScale;
                else
                {
                    float scale = Mathf.Lerp(scaleFrom, scaleTo, t);
                    transform.localScale = new Vector3(scale, scale, 1f);
                }
                Color c = startColor;
                c.a = startColor.a * (1f - t);
                sr.color = c;
            }
        }
    }
}
