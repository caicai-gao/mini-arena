// ============================================================================
// AudioManager.cs —— 纯代码合成音频系统（不下载、不依赖任何音频素材）
//
// 设计要点：
//   * 单例 + DontDestroyOnLoad；场景里没有时由 Ensure() 运行时 AddComponent 到 NetManager。
//   * 全部 AudioClip 由 AudioClip.Create 手写采样生成，44100Hz 单声道：
//       bgm(8s loop) / ui_click / hit_light / hit_heavy / skill / hurt / kill / death
//   * 4 个 AudioSource 轮询播放音效，避免同一帧多个音效互相打断；
//     BGM 单独一个 AudioSource，loop = true，进战斗播放、回主菜单停止。
//   * 播放接口：AudioManager.Play("hit_light")；M 键切换静音并打印日志。
// ============================================================================

using System;
using System.Collections.Generic;
using UnityEngine;

namespace Game.Audio
{
    /// <summary>全局音频管理器：代码合成音效 + BGM + 静音开关</summary>
    public class AudioManager : MonoBehaviour
    {
        #region 常量

        private const int SampleRate = 44100;
        private const int SfxSourceCount = 4; // 4 个音效通道轮询，避免互相打断
        private const float BgmVolume = 0.22f;
        private const string BgmKey = "bgm";

        #endregion

        #region 单例

        public static AudioManager Instance { get; private set; }

        /// <summary>
        /// 确保场景中存在 AudioManager：优先复用已有单例/场景实例，
        /// 否则运行时 AddComponent 到 NetManager（找不到就自建常驻物体）。
        /// </summary>
        public static AudioManager Ensure()
        {
            if (Instance != null) return Instance;

            AudioManager existing = FindObjectOfType<AudioManager>();
            if (existing != null) return existing;

            GameObject host = GameObject.Find("NetManager");
            if (host == null)
            {
                var net = FindObjectOfType<Game.Net.NetClient>();
                host = net != null ? net.gameObject : new GameObject("NetManager");
            }
            return host.AddComponent<AudioManager>();
        }

        #endregion

        #region 私有字段

        private readonly Dictionary<string, AudioClip> clips = new Dictionary<string, AudioClip>();
        private readonly AudioSource[] sfxSources = new AudioSource[SfxSourceCount];
        private int nextSfxIndex;
        private AudioSource bgmSource;
        private bool muted;

        #endregion

        #region 生命周期

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }
            Instance = this;
            DontDestroyOnLoad(gameObject);

            BuildAllClips();
            BuildSources();
            // 自检日志：确认合成音频已就绪（验收用）
            Debug.Log("[音频] 初始化完成 -> " + DescribeClips());
        }

        private void Update()
        {
            if (Input.GetKeyDown(KeyCode.M)) ToggleMute();
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        #endregion

        #region 对外接口

        /// <summary>播放一次音效；名称不存在或静音时静默忽略</summary>
        public static void Play(string clipName)
        {
            var mgr = Instance ?? Ensure();
            if (mgr == null || mgr.muted) return;
            if (!mgr.clips.TryGetValue(clipName, out AudioClip clip) || clip == null) return;

            AudioSource src = mgr.sfxSources[mgr.nextSfxIndex % SfxSourceCount];
            mgr.nextSfxIndex++;
            src.clip = clip;
            src.Play();
        }

        /// <summary>进入战斗后开始播放循环 BGM</summary>
        public void StartBgm()
        {
            if (bgmSource == null || !clips.TryGetValue(BgmKey, out AudioClip bgm)) return;
            if (bgmSource.clip != bgm)
            {
                bgmSource.clip = bgm;
                bgmSource.loop = true;
                bgmSource.volume = BgmVolume;
            }
            if (!bgmSource.isPlaying) bgmSource.Play();
            // 自检日志：确认 BGM 真正进入播放态（验收用）
            Debug.Log($"[音频] BGM 开始 playing={bgmSource.isPlaying} mute={bgmSource.mute} vol={bgmSource.volume:F2}");
        }

        /// <summary>回主菜单停止 BGM</summary>
        public void StopBgm()
        {
            if (bgmSource != null && bgmSource.isPlaying) bgmSource.Stop();
            Debug.Log("[音频] BGM 停止");
        }

        /// <summary>M 键切换静音，并按约定打印中文日志</summary>
        public void ToggleMute()
        {
            muted = !muted;
            if (bgmSource != null) bgmSource.mute = muted;
            for (int i = 0; i < SfxSourceCount; i++)
            {
                if (sfxSources[i] != null) sfxSources[i].mute = muted;
            }
            Debug.Log($"[音频] 静音={muted.ToString().ToLowerInvariant()}");
        }

        public bool IsMuted => muted;

        /// <summary>设置全局静音（供 HUD 音量按钮与 PlayerPrefs 使用）</summary>
        public void SetMute(bool value)
        {
            muted = value;
            if (bgmSource != null) bgmSource.mute = muted;
            for (int i = 0; i < SfxSourceCount; i++)
            {
                if (sfxSources[i] != null) sfxSources[i].mute = muted;
            }
            Debug.Log($"[音频] 静音={muted.ToString().ToLowerInvariant()}");
        }

        /// <summary>返回所有 clip 的采样数与时长，便于自测核对</summary>
        public string DescribeClips()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kv in clips)
            {
                AudioClip c = kv.Value;
                sb.Append($"{kv.Key}: samples={c.samples} length={c.length:F3}s; ");
            }
            return sb.ToString();
        }

        #endregion

        #region 通道构建

        private void BuildSources()
        {
            for (int i = 0; i < SfxSourceCount; i++)
            {
                var go = new GameObject("SfxSource_" + i);
                go.transform.SetParent(transform, false);
                var src = go.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = false;
                src.volume = 0.45f;
                src.mute = muted;
                sfxSources[i] = src;
            }
            var bgmGo = new GameObject("BgmSource");
            bgmGo.transform.SetParent(transform, false);
            bgmSource = bgmGo.AddComponent<AudioSource>();
            bgmSource.playOnAwake = false;
            bgmSource.loop = true;
            bgmSource.volume = BgmVolume;
            bgmSource.mute = muted;
        }

        #endregion

        #region 采样合成

        private void BuildAllClips()
        {
            clips[BgmKey] = MakeBgm();
            clips["ui_click"] = MakeUiClick();
            clips["hit_light"] = MakeHitLight();
            clips["hit_heavy"] = MakeHitHeavy();
            clips["skill"] = MakeSkill();
            clips["hurt"] = MakeHurt();
            clips["kill"] = MakeKill();
            clips["death"] = MakeDeath();
        }

        private static AudioClip CreateClip(string name, float[] data)
        {
            AudioClip clip = AudioClip.Create(name, data.Length, 1, SampleRate, false);
            clip.SetData(data, 0);
            return clip;
        }

        private static float Square(float phase) => Mathf.Sin(phase) >= 0f ? 1f : -1f;

        /// <summary>bgm：8-bit 循环（Am-F-C-G 琶音，正弦+方波混合，8 秒，音量 0.22）</summary>
        private static AudioClip MakeBgm()
        {
            // 4 个和弦 × 2 秒 = 8 秒；每 0.5 秒一个琶音音符
            float[][] chords =
            {
                new[] { 220.00f, 261.63f, 329.63f, 440.00f }, // Am
                new[] { 174.61f, 220.00f, 261.63f, 349.23f }, // F
                new[] { 261.63f, 329.63f, 392.00f, 523.25f }, // C
                new[] { 196.00f, 246.94f, 293.66f, 392.00f }, // G
            };
            const float noteDur = 0.5f;
            int total = (int)(SampleRate * 8f);
            float[] data = new float[total];
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                int chordIdx = Math.Min(3, (int)(t / 2f));
                int noteIdx = Math.Min(3, (int)((t % 2f) / noteDur));
                float freq = chords[chordIdx][noteIdx];
                float local = t % noteDur;
                // 每个音符起音快、尾部渐弱，循环接缝处归零避免爆音
                float env = Mathf.Min(1f, local / 0.01f) * Mathf.Clamp01((noteDur - local) / 0.12f);
                float phase = 2f * Mathf.PI * freq * t;
                float wave = 0.6f * Mathf.Sin(phase) + 0.4f * Square(phase);
                data[i] = wave * env * BgmVolume;
            }
            return CreateClip("bgm", data);
        }

        /// <summary>ui_click：80ms 方波 880Hz</summary>
        private static AudioClip MakeUiClick()
        {
            int total = (int)(SampleRate * 0.08f);
            float[] data = new float[total];
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float env = Mathf.Clamp01((0.08f - t) / 0.02f);
                data[i] = Square(2f * Mathf.PI * 880f * t) * env * 0.30f;
            }
            return CreateClip("ui_click", data);
        }

        /// <summary>hit_light：120ms 噪声脉冲 + 220Hz 低频</summary>
        private static AudioClip MakeHitLight()
        {
            var rng = new System.Random(1101);
            int total = (int)(SampleRate * 0.12f);
            float[] data = new float[total];
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float env = Mathf.Exp(-t * 26f);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0) * Mathf.Exp(-t * 55f);
                float low = Mathf.Sin(2f * Mathf.PI * 220f * t) * env;
                data[i] = (noise * 0.55f + low * 0.65f) * Mathf.Clamp01((0.12f - t) / 0.01f);
            }
            return CreateClip("hit_light", data);
        }

        /// <summary>hit_heavy：260ms 140Hz 低频 + 噪声</summary>
        private static AudioClip MakeHitHeavy()
        {
            var rng = new System.Random(2202);
            int total = (int)(SampleRate * 0.26f);
            float[] data = new float[total];
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float env = Mathf.Exp(-t * 11f);
                float noise = (float)(rng.NextDouble() * 2.0 - 1.0) * Mathf.Exp(-t * 28f);
                float low = Mathf.Sin(2f * Mathf.PI * 140f * t) * env;
                data[i] = (noise * 0.45f + low * 0.75f) * Mathf.Clamp01((0.26f - t) / 0.015f);
            }
            return CreateClip("hit_heavy", data);
        }

        /// <summary>skill：400ms 扫频 300 到 900Hz</summary>
        private static AudioClip MakeSkill()
        {
            int total = (int)(SampleRate * 0.40f);
            float[] data = new float[total];
            float phase = 0f;
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float p = t / 0.40f;
                float freq = Mathf.Lerp(300f, 900f, p);
                phase += 2f * Mathf.PI * freq / SampleRate;
                float env = Mathf.Min(1f, t / 0.01f) * Mathf.Clamp01((0.40f - t) / 0.05f);
                data[i] = Mathf.Sin(phase) * env * 0.42f;
            }
            return CreateClip("skill", data);
        }

        /// <summary>hurt：100ms 扫频 500 到 200Hz</summary>
        private static AudioClip MakeHurt()
        {
            int total = (int)(SampleRate * 0.10f);
            float[] data = new float[total];
            float phase = 0f;
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float p = t / 0.10f;
                float freq = Mathf.Lerp(500f, 200f, p);
                phase += 2f * Mathf.PI * freq / SampleRate;
                float env = Mathf.Clamp01((0.10f - t) / 0.02f);
                data[i] = Mathf.Sin(phase) * env * 0.42f;
            }
            return CreateClip("hurt", data);
        }

        /// <summary>kill：300ms 两音上行 660 到 990Hz</summary>
        private static AudioClip MakeKill()
        {
            int total = (int)(SampleRate * 0.30f);
            float[] data = new float[total];
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float freq = t < 0.15f ? 660f : 990f;
                float local = t < 0.15f ? t : t - 0.15f;
                float env = Mathf.Min(1f, local / 0.008f) * Mathf.Clamp01((0.15f - local) / 0.03f);
                float phase = 2f * Mathf.PI * freq * local;
                data[i] = (0.65f * Mathf.Sin(phase) + 0.35f * Square(phase)) * env * 0.40f;
            }
            return CreateClip("kill", data);
        }

        /// <summary>death：600ms 下行 400 到 120Hz</summary>
        private static AudioClip MakeDeath()
        {
            int total = (int)(SampleRate * 0.60f);
            float[] data = new float[total];
            float phase = 0f;
            for (int i = 0; i < total; i++)
            {
                float t = i / (float)SampleRate;
                float p = t / 0.60f;
                float freq = Mathf.Lerp(400f, 120f, p);
                phase += 2f * Mathf.PI * freq / SampleRate;
                float env = Mathf.Min(1f, t / 0.01f) * Mathf.Clamp01((0.60f - t) / 0.08f);
                data[i] = (0.7f * Mathf.Sin(phase) + 0.3f * Square(phase)) * env * 0.42f;
            }
            return CreateClip("death", data);
        }

        #endregion
    }
}
