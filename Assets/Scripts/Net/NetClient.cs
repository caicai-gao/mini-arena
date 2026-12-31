// ============================================================================
// NetClient.cs —— 2D 俯视角多人对战游戏 TCP 客户端
//
// 协议格式（与 game.proto / Netty 服务端严格一致）：
//   [ 4 字节大端长度 N ][ N 字节 Packet 的 Protobuf 序列化数据 ]
//   * 长度 N 只表示 Packet 部分的字节数，不含 4 字节长度头。
//   * 大端字节序与 Netty LengthFieldBasedFrameDecoder 默认行为一致。
//
// 线程模型：
//   * 后台接收线程负责读取 socket、按长度解包、Protobuf 反序列化，然后入队；
//   * Update() 运行在 Unity 主线程，负责消费队列并派发事件，
//     因此业务层（Login / Room / Battle / UIMgr）可直接在回调里访问 Unity API。
//   * 自带心跳：定时发送 HeartBeatReq，并根据服务器响应计算 RTT；
//     超过 heartbeatTimeout 未收到任何服务器消息即判定断线。
//
// 依赖：Google.Protobuf.dll（Assets/Plugins 下）+ GameProto.cs（由 game.proto 生成）
// ============================================================================

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using Game.Protocol;
using Google.Protobuf;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// TCP 网络客户端，挂载到场景中常驻 GameObject 上即可使用。
    /// </summary>
    public class NetClient : MonoBehaviour
    {
        #region Inspector 可配置参数

        [Header("服务器地址")]
        [SerializeField] private string host = "127.0.0.1";
        [SerializeField] private int port = 8888;

        [Header("分包与心跳")]
        [Tooltip("单帧 Protobuf 数据允许的最大字节数，防止异常包占用过多内存")]
        [SerializeField] private int maxPacketSize = 1024 * 1024; // 1 MB
        [Tooltip("心跳发送间隔（秒）")]
        [SerializeField] private float heartbeatInterval = 5f;
        [Tooltip("超过该时间未收到服务器任何消息则判定连接超时（秒）")]
        [SerializeField] private float heartbeatTimeout = 15f;

        #endregion

        #region 对外事件（全部在 Unity 主线程触发）

        /// <summary>连接建立成功</summary>
        public event Action OnConnected;

        /// <summary>连接断开（对端关闭、网络异常或心跳超时）</summary>
        public event Action OnDisconnected;

        /// <summary>收到任意服务器封包，业务层可按 BodyCase 自行分发</summary>
        public event Action<Packet> OnPacket;

        /// <summary>收到心跳响应</summary>
        public event Action<HeartBeatRsp> OnHeartBeatRsp;

        /// <summary>收到登录响应</summary>
        public event Action<LoginRsp> OnLoginRsp;

        #endregion

        #region 私有字段

        private TcpClient tcpClient;
        private NetworkStream stream;
        private Thread receiveThread;
        private readonly object sendLock = new object(); // 保护 stream.Write 与关闭操作

        // 接收线程写入、Update 主线程消费的消息队列（线程安全，解决跨线程访问 Unity API 问题）
        private readonly ConcurrentQueue<Packet> recvQueue = new ConcurrentQueue<Packet>();

        // 连接/断开等状态回调先入队，再由 Update 切回主线程执行
        private readonly ConcurrentQueue<Action> mainThreadEvents = new ConcurrentQueue<Action>();

        private volatile bool running;   // 接收线程循环标志
        private volatile bool connected; // 当前是否已连接
        private float lastHeartbeatSentTime; // 上次发送心跳的主线程时间
        private float lastReceiveTime;       // 上次收到服务器消息的主线程时间
        private long lastRttMs;              // 最近一次心跳往返延迟（毫秒）

        #endregion

        #region 公开属性

        /// <summary>当前是否已连接</summary>
        public bool IsConnected => connected;

        /// <summary>最近一次心跳测得的往返延迟（毫秒）</summary>
        public long LastRttMs => lastRttMs;

        public string Host { get => host; set => host = value; }
        public int Port { get => port; set => port = value; }

        #endregion

        #region 连接与断开

        /// <summary>
        /// 异步发起连接（不阻塞主线程）。
        /// 可传参覆盖 Inspector 中的 host / port。
        /// </summary>
        public void Connect(string targetHost = null, int targetPort = 0)
        {
            if (connected)
            {
                Debug.LogWarning("[NetClient] 已经处于连接状态，忽略重复 Connect");
                return;
            }

            if (!string.IsNullOrEmpty(targetHost)) host = targetHost;
            if (targetPort > 0) port = targetPort;

            // 清理上一轮连接可能残留的消息
            while (recvQueue.TryDequeue(out _)) { }
            while (mainThreadEvents.TryDequeue(out _)) { }

            running = true;
            receiveThread = new Thread(ReceiveLoop)
            {
                IsBackground = true, // 主线程退出时后台线程自动结束
                Name = "NetClientReceiveThread"
            };
            receiveThread.Start();

            Debug.Log($"[NetClient] 正在连接 {host}:{port} ...");
        }

        /// <summary>
        /// 主动断开连接，释放 socket 并结束接收线程。
        /// </summary>
        public void Disconnect()
        {
            running = false;
            CloseSocket();
            receiveThread = null;
        }

        #endregion

        #region 消息发送

        /// <summary>
        /// 发送一个 Packet：序列化为 Protobuf 后加上 4 字节大端长度头。
        /// </summary>
        public void Send(Packet packet)
        {
            if (packet == null) return;

            byte[] body = packet.ToByteArray();
            if (body.Length > maxPacketSize)
            {
                Debug.LogError($"[NetClient] 待发送消息过大（{body.Length} 字节），已丢弃");
                return;
            }

            // 组帧：高字节在前（大端），与服务端解码器一致
            byte[] frame = new byte[4 + body.Length];
            frame[0] = (byte)(body.Length >> 24);
            frame[1] = (byte)(body.Length >> 16);
            frame[2] = (byte)(body.Length >> 8);
            frame[3] = (byte)body.Length;
            Buffer.BlockCopy(body, 0, frame, 4, body.Length);

            // 加锁避免多线程同时写入导致帧数据交错
            lock (sendLock)
            {
                if (!connected || stream == null) return;
                try
                {
                    stream.Write(frame, 0, frame.Length);
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[NetClient] 发送失败: {e.Message}");
                }
            }
        }

        /// <summary>发送心跳请求，携带客户端毫秒时间戳用于计算 RTT</summary>
        public void SendHeartBeat()
        {
            Send(new Packet
            {
                HeartBeatReq = new HeartBeatReq
                {
                    ClientTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                }
            });
        }

        /// <summary>发送登录请求</summary>
        public void SendLogin(string account, string password)
        {
            Send(new Packet
            {
                LoginReq = new LoginReq
                {
                    Account = account,
                    Password = password
                }
            });
        }

        #endregion

        #region 接收线程

        /// <summary>
        /// 后台线程：连接服务器并循环读取「4 字节长度头 + Protobuf 数据」。
        /// </summary>
        private void ReceiveLoop()
        {
            try
            {
                tcpClient = new TcpClient();
                tcpClient.NoDelay = true; // 关闭 Nagle 算法，降低心跳等小包延迟
                tcpClient.Connect(host, port);
                stream = tcpClient.GetStream();

                connected = true;
                // 连接事件切回主线程执行
                mainThreadEvents.Enqueue(() =>
                {
                    float now = Time.realtimeSinceStartup;
                    lastHeartbeatSentTime = now;
                    lastReceiveTime = now;
                    OnConnected?.Invoke();
                });
                Debug.Log($"[NetClient] 连接成功 {host}:{port}");

                byte[] header = new byte[4];
                while (running)
                {
                    // 1. 读取 4 字节大端长度头（ReadExactly 保证读满 4 字节，兼容 TCP 拆包）
                    if (!ReadExactly(header, 0, 4)) break;
                    uint bodyLength = ReadBigEndianUInt32(header);

                    // 2. 校验包长，防止异常/恶意长度导致越界或内存暴涨
                    if (bodyLength == 0 || bodyLength > (uint)maxPacketSize)
                    {
                        Debug.LogError($"[NetClient] 非法包长 {bodyLength}，关闭连接");
                        break;
                    }

                    // 3. 按声明长度读满整包（解决粘包 / 半包问题）
                    byte[] body = new byte[(int)bodyLength];
                    if (!ReadExactly(body, 0, body.Length)) break;

                    // 4. Protobuf 反序列化并入队，交由 Update 在主线程消费
                    Packet packet = Packet.Parser.ParseFrom(body);
                    recvQueue.Enqueue(packet);
                }
            }
            catch (Exception e)
            {
                if (running)
                {
                    Debug.LogWarning($"[NetClient] 接收异常: {e.Message}");
                }
            }
            finally
            {
                bool wasConnected = connected;
                running = false;
                connected = false;
                CloseSocket();

                // 仅当曾经成功连接过才通知断开，避免连接失败时误报
                if (wasConnected)
                {
                    mainThreadEvents.Enqueue(() => OnDisconnected?.Invoke());
                }
                Debug.Log("[NetClient] 连接已断开");
            }
        }

        /// <summary>
        /// 从网络流中恰好读取 count 字节；对端关闭或连接中断时返回 false。
        /// </summary>
        private bool ReadExactly(byte[] buffer, int offset, int count)
        {
            int received = 0;
            while (received < count && running)
            {
                int n = stream.Read(buffer, offset + received, count - received);
                if (n <= 0) return false; // stream.Read 返回 0 表示对端已关闭
                received += n;
            }
            return received == count;
        }

        /// <summary>把 4 字节大端字节解析为无符号 32 位整数</summary>
        private static uint ReadBigEndianUInt32(byte[] b)
        {
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        #endregion

        #region 主线程 Update

        private void Update()
        {
            // 1. 主线程执行连接/断开等状态回调
            while (mainThreadEvents.TryDequeue(out var action))
            {
                action();
            }

            // 2. 主线程消费接收队列：所有业务回调都运行在 Unity 主线程
            while (recvQueue.TryDequeue(out var packet))
            {
                lastReceiveTime = Time.realtimeSinceStartup;
                Dispatch(packet);
            }

            if (!connected) return;

            float now = Time.realtimeSinceStartup;

            // 3. 定时发送心跳
            if (now - lastHeartbeatSentTime >= heartbeatInterval)
            {
                lastHeartbeatSentTime = now;
                SendHeartBeat();
            }

            // 4. 心跳超时检测：长时间收不到任何服务器消息则主动断开
            if (now - lastReceiveTime >= heartbeatTimeout)
            {
                Debug.LogWarning("[NetClient] 心跳超时，判定连接已失效");
                Disconnect();
            }
        }

        /// <summary>按 Packet 的 oneof 类型把消息分发给对应事件</summary>
        private void Dispatch(Packet packet)
        {
            OnPacket?.Invoke(packet);

            switch (packet.BodyCase)
            {
                case Packet.BodyOneofCase.HeartBeatRsp:
                    // 用服务端回传的 client_time 计算往返延迟 RTT
                    long rtt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                               - packet.HeartBeatRsp.ClientTime;
                    lastRttMs = Math.Max(0, rtt);
                    OnHeartBeatRsp?.Invoke(packet.HeartBeatRsp);
                    break;

                case Packet.BodyOneofCase.LoginRsp:
                    OnLoginRsp?.Invoke(packet.LoginRsp);
                    break;

                // ---- 服务端 -> 客户端的业务消息 ----
                // 房间与位置广播由各业务层（RoomManager / BattleMoveController）通过 OnPacket 处理，
                // 网络层这里只做“已登记、静默放行”，否则 20Hz 的位置广播会刷满控制台警告。
                case Packet.BodyOneofCase.CreateRoomRsp:
                case Packet.BodyOneofCase.RoomPlayerListBroadcast:
                case Packet.BodyOneofCase.PlayerPositionBroadcast:
                case Packet.BodyOneofCase.DamageEvent:
                case Packet.BodyOneofCase.KillEvent:
                case Packet.BodyOneofCase.RespawnEvent:
                case Packet.BodyOneofCase.ZoneClaimEvent:
                case Packet.BodyOneofCase.SkillEvent:
                case Packet.BodyOneofCase.CooldownEvent:
                case Packet.BodyOneofCase.ClassSelectEvent:
                // 第 22 轮：抢金币与 3 分钟计分赛业务消息，交由 CoinField / BattleHud 通过 OnPacket 处理
                case Packet.BodyOneofCase.CoinSync:
                case Packet.BodyOneofCase.CoinPickEvent:
                case Packet.BodyOneofCase.MatchStateEvent:
                case Packet.BodyOneofCase.MatchResultEvent:
                case Packet.BodyOneofCase.StreakEvent:
                    break;

                // 以下是客户端 -> 服务端的请求类型，正常情况下客户端不会收到，直接忽略
                case Packet.BodyOneofCase.HeartBeatReq:
                case Packet.BodyOneofCase.LoginReq:
                case Packet.BodyOneofCase.CreateRoomReq:
                case Packet.BodyOneofCase.JoinRoomReq:
                case Packet.BodyOneofCase.MoveInputReq:
                case Packet.BodyOneofCase.AttackReq:
                case Packet.BodyOneofCase.RespawnReq:
                case Packet.BodyOneofCase.SkillReq:
                case Packet.BodyOneofCase.ClassSelectReq:
                    break;

                case Packet.BodyOneofCase.None:
                default:
                    // 只有真正解析不出业务类型的空包/未知包才告警，便于排查协议不一致
                    Debug.LogWarning($"[NetClient] 收到空包或未知消息类型：{packet.BodyCase}");
                    break;
            }
        }

        #endregion

        #region 生命周期清理

        private void CloseSocket()
        {
            lock (sendLock)
            {
                try { stream?.Close(); } catch { /* 忽略关闭时的异常 */ }
                try { tcpClient?.Close(); } catch { /* 忽略关闭时的异常 */ }
                stream = null;
                tcpClient = null;
            }
        }

        private void OnDestroy()
        {
            Disconnect();
        }

        private void OnApplicationQuit()
        {
            Disconnect();
        }

        #endregion
    }
}
