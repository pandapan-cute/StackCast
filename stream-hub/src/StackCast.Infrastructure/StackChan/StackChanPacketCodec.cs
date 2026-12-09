using System.Buffers.Binary;
using StackCast.Domain.StackChan;

namespace StackCast.Infrastructure.StackChan;

/// <summary>
/// StackChan (CoreS3) との BLE パケットの符号化・復号。すべて little-endian。
/// 仕様の原典は firmware/include/ble_protocol.h と firmware/src/main.cpp。
/// </summary>
public static class StackChanPacketCodec
{
    /// <summary>ホスト → 端末のヘッダ。</summary>
    public const byte HeaderToDevice = 0xAA;

    /// <summary>端末 → ホストのヘッダ。</summary>
    public const byte HeaderFromDevice = 0x55;

    /// <summary>表情パケットのタイプ。</summary>
    public const byte TypeExpression = 0x02;

    /// <summary>Heartbeat（Ping / Pong）のタイプ。</summary>
    public const byte TypeHeartbeat = 0x10;

    /// <summary>リップシンクパケット（SC）の先頭 2 バイト。</summary>
    private const byte ScMagic0 = (byte)'S';
    private const byte ScMagic1 = (byte)'C';

    /// <summary>SC パケットのバージョン。</summary>
    public const byte ScVersion = 1;

    /// <summary>SC パケットのヘッダ長（magic 2 + version 1 + sequence 2 + count 1）。</summary>
    public const int ScHeaderLength = 6;

    /// <summary>SC パケット内の 1 点のバイト数（timestamp 4 + lip 1 + yaw 2）。</summary>
    public const int ScPointLength = 7;

    /// <summary>1 パケットに載せる最大点数。count が 1 バイトのため 255 が上限。BLE の MTU に収まるよう小さめにしている。</summary>
    public const int MaxPointsPerScPacket = 20;

    /// <summary>表情パケット（3 バイト）を作る。</summary>
    public static byte[] EncodeExpression(StackChanExpression expression) =>
        [HeaderToDevice, TypeExpression, (byte)expression];

    /// <summary>Heartbeat（Ping）パケット（4 バイト）を作る。</summary>
    public static byte[] EncodeHeartbeat(ushort sequence)
    {
        var packet = new byte[4];
        packet[0] = HeaderToDevice;
        packet[1] = TypeHeartbeat;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(2), sequence);
        return packet;
    }

    /// <summary>端末からの通知が Pong（Heartbeat 応答）かどうか。</summary>
    public static bool IsPong(ReadOnlySpan<byte> notification) =>
        notification.Length >= 2 && notification[0] == HeaderFromDevice && notification[1] == TypeHeartbeat;

    /// <summary>
    /// リップシンク（SC）パケットを作る。<paramref name="sequence"/> 0 は発話の先頭パケットを表す。
    /// </summary>
    /// <param name="sequence">パケット番号。発話ごとに 0 から振る。</param>
    /// <param name="points">1 パケット分の点。<see cref="MaxPointsPerScPacket"/> 以下であること。</param>
    public static byte[] EncodeLipSync(ushort sequence, IReadOnlyList<LipSyncPoint> points)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(points.Count, MaxPointsPerScPacket);

        var packet = new byte[ScHeaderLength + points.Count * ScPointLength];
        packet[0] = ScMagic0;
        packet[1] = ScMagic1;
        packet[2] = ScVersion;
        BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(3), sequence);
        packet[5] = (byte)points.Count;

        for (var i = 0; i < points.Count; i++)
        {
            var offset = ScHeaderLength + i * ScPointLength;
            var point = points[i];
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(offset), point.TimestampMs);
            packet[offset + 4] = point.Lip;
            BinaryPrimitives.WriteInt16LittleEndian(packet.AsSpan(offset + 5), point.Yaw);
        }

        return packet;
    }
}
