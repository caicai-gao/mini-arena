# Netty 游戏服务端（端口 8888）

与 Unity 客户端 `Assets/Scripts/Net/NetClient.cs` 配套，实现 4 字节大端长度前缀分包 + Protobuf 编解码 + 会话管理 + 心跳检测。

## 目录结构

```
Server/
├── pom.xml                                   # Maven 依赖与启动配置
└── src/main/java/
    ├── com/game/protocol/GameProto.java      # 由 game.proto 生成的 Java 消息类（勿手改）
    └── com/game/server/
        ├── GameServer.java                   # 启动入口与 Pipeline 装配
        ├── PacketFrameDecoder.java           # 4 字节大端长度解码器（继承 LengthFieldBasedFrameDecoder）
        ├── HeartbeatHandler.java             # 读空闲心跳超时检测
        ├── Session.java                      # 单个客户端会话
        ├── SessionManager.java               # 会话注册表、单点发送与广播
        └── GameMessageHandler.java           # 心跳回包与登录处理
```

## 帧格式

```
[ 4 字节大端长度 N ][ N 字节 Packet 的 Protobuf 数据 ]
```
长度 N 只描述 Packet 数据部分，不含 4 字节长度头；与客户端 `NetClient.cs` 及 Netty `LengthFieldPrepender(4)` 一致。

## 编译与运行

需要 JDK 8+ 与 Maven：

```bash
cd Server
mvn compile exec:java -Dexec.mainClass=com.game.server.GameServer
```

也可以直接编译后运行（需自行准备 Netty 4.1.100.Final 子模块与 protobuf-java 3.25.3 的 jar）：

```bash
javac -encoding UTF-8 -cp "<netty jars>;<protobuf-java jar>" -d out $(find src/main/java -name "*.java")
java -cp "out;<netty jars>;<protobuf-java jar>" com.game.server.GameServer
```

登录测试：任意非空账号，密码 `123456`。

## 修改协议后重新生成代码

在项目根目录执行（需 protoc 3.25.3，且保持在含中文的项目根目录下用相对路径，避免 protoc 的中文绝对路径问题）：

```bash
protoc --proto_path=Protocol --csharp_out=Assets/Scripts/Net --java_out=Server/src/main/java Protocol/game.proto
```

其中 C# 生成文件为 `Assets/Scripts/Net/Game.cs`，Java 生成文件为 `Server/src/main/java/com/game/protocol/GameProto.java`。Unity 客户端还依赖 `Assets/Plugins/Google.Protobuf.dll` 与 `System.Runtime.CompilerServices.Unsafe.dll`。

## 心跳参数

- 客户端：每 5 秒发送一次 `HeartBeatReq`，15 秒未收到任何消息判定超时。
- 服务端：`IdleStateHandler` 读空闲 15 秒触发 `HeartbeatHandler` 关闭连接并清理会话。
