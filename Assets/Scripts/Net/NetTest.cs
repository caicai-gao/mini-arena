using UnityEngine;
using Game;
using Game.Net;

public class NetTest : MonoBehaviour
{
    private NetClient net;

    // 同一物体上如果被误挂了多个 NetTest，只让第一个生效，避免重复连接
    private static readonly System.Collections.Generic.HashSet<int> startedObjects
        = new System.Collections.Generic.HashSet<int>();

    void Start()
    {
        if (!startedObjects.Add(gameObject.GetInstanceID()))
        {
            Debug.LogWarning("[NetTest] 同一物体上存在多个 NetTest，已禁用多余实例");
            enabled = false;
            return;
        }

        // 复用同一物体上已有的 NetClient，避免重复 AddComponent 导致多条连接、重复登录
        net = GetComponent<NetClient>();
        if (net == null)
        {
            net = gameObject.AddComponent<NetClient>();
        }

        // 连接成功回调
        net.OnConnected += () =>
        {
            Debug.Log("✅ 连上服务端了");
            // 连接成功之后发登录
            net.SendLogin("alice", "123456");
        };

        // 登录返回回调
        net.OnLoginRsp += (rsp) =>
        {
            Debug.Log($"✅ 登录结果：code={rsp.Code}, msg={rsp.Message}, playerId={rsp.PlayerId}");
        };

        // 心跳回执回调
        net.OnHeartBeatRsp += (rsp) =>
        {
            Debug.Log($"心跳 RTT：{net.LastRttMs} ms");
        };

        // 开始连接本地服务端
        net.Connect("127.0.0.1", 8888);
    }
}
