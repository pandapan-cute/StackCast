using StackCast.Domain.StackChan;
using StackCast.Infrastructure.StackChan;

namespace StackCast.UnitTests.StackChan;

public class StackChanPacketCodecTests
{
    [Fact]
    public void 表情パケットは_AA_02_表情IDの3バイトになる()
    {
        var packet = StackChanPacketCodec.EncodeExpression(StackChanExpression.Happy);

        Assert.Equal(new byte[] { 0xAA, 0x02, 0x01 }, packet);
    }

    [Fact]
    public void Heartbeatのシーケンスはリトルエンディアンで載る()
    {
        var packet = StackChanPacketCodec.EncodeHeartbeat(0x0102);

        Assert.Equal(new byte[] { 0xAA, 0x10, 0x02, 0x01 }, packet);
    }

    [Fact]
    public void 端末からのPongだけをHeartbeat応答として判定する()
    {
        Assert.True(StackChanPacketCodec.IsPong(new byte[] { 0x55, 0x10, 0x01, 0x00 }));
        Assert.False(StackChanPacketCodec.IsPong(new byte[] { 0xAA, 0x10, 0x01, 0x00 }));
        Assert.False(StackChanPacketCodec.IsPong(new byte[] { 0x55 }));
    }

    [Fact]
    public void リップシンクパケットは_SC_ヘッダと7バイトの点を符号化する()
    {
        var points = new[]
        {
            new LipSyncPoint(0x01020304, 0x7F, -1),
            new LipSyncPoint(100, 0, 90),
        };

        var packet = StackChanPacketCodec.EncodeLipSync(0x0102, points);

        Assert.Equal(
            new byte[]
            {
                (byte)'S', (byte)'C', 0x01, 0x02, 0x01, 0x02,
                0x04, 0x03, 0x02, 0x01, 0x7F, 0xFF, 0xFF,
                0x64, 0x00, 0x00, 0x00, 0x00, 0x5A, 0x00,
            },
            packet);
    }

    [Fact]
    public void リップシンクの点数が上限を超えると例外になる()
    {
        var points = Enumerable.Repeat(new LipSyncPoint(0, 0, 0), StackChanPacketCodec.MaxPointsPerScPacket + 1).ToArray();

        Assert.Throws<ArgumentOutOfRangeException>(() => StackChanPacketCodec.EncodeLipSync(0, points));
    }

    [Fact]
    public void BLEアドレスは区切り記号を外して48ビット整数になる()
    {
        Assert.Equal(0x441BF6E48299UL, StackChanBleClient.ParseAddress("44:1B:F6:E4:82:99"));
    }

    [Theory]
    [InlineData("44:1B:F6:E4:82")]
    [InlineData("ZZ:1B:F6:E4:82:99")]
    public void 不正なBLEアドレスは例外になる(string address)
    {
        Assert.Throws<ArgumentException>(() => StackChanBleClient.ParseAddress(address));
    }
}
