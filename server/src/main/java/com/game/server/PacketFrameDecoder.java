package com.game.server;

import io.netty.handler.codec.LengthFieldBasedFrameDecoder;

/**
 * 长度前缀解码器：帧格式为 [4 字节大端长度 N][N 字节 Protobuf 数据]。
 *
 * 继承 Netty 的 LengthFieldBasedFrameDecoder，自动处理 TCP 粘包与半包：
 *   - lengthFieldOffset = 0：长度字段位于帧起始处；
 *   - lengthFieldLength = 4：长度字段占 4 字节，默认大端字节序；
 *   - lengthAdjustment  = 0：长度值就是后续 Protobuf 数据长度；
 *   - initialBytesToStrip = 4：剥离 4 字节长度头，只把 Protobuf 数据交给下游解码。
 */
public class PacketFrameDecoder extends LengthFieldBasedFrameDecoder {
    public PacketFrameDecoder(int maxFrameLength) {
        super(maxFrameLength, 0, 4, 0, 4);
    }
}
