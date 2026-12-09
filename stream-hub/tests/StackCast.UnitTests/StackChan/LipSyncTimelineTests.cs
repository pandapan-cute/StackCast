using System.Linq;
using StackCast.Domain.StackChan;

namespace StackCast.UnitTests.StackChan;

public class LipSyncTimelineTests
{
    // 1000Hz にすると 1 窓が 20 サンプルになり、時刻と窓の対応が追いやすい。
    private const int SampleRateHz = 1000;

    [Fact]
    public void 無音の音声では全ての点で口が閉じたままになる()
    {
        var points = LipSyncTimeline.FromSamples(new short[200], SampleRateHz);

        Assert.All(points, point => Assert.Equal(0, point.Lip));
    }

    [Fact]
    public void 点は20ms間隔で並び_末尾に口を閉じた点が付く()
    {
        var loud = Enumerable.Repeat((short)16000, 200).ToArray();

        var points = LipSyncTimeline.FromSamples(loud, SampleRateHz);

        for (var i = 0; i < points.Count; i++)
        {
            Assert.Equal((uint)(i * LipSyncTimeline.WindowMs), points[i].TimestampMs);
        }

        Assert.Equal(0, points[^1].Lip);
        Assert.True(points[^2].Lip > 0);
    }

    [Fact]
    public void 音量が大きいほど口の開きが大きくなる()
    {
        var quiet = Enumerable.Repeat((short)1000, 200).ToArray();
        var loud = Enumerable.Repeat((short)20000, 200).ToArray();

        var quietMax = LipSyncTimeline.FromSamples(quiet, SampleRateHz).Max(point => point.Lip);
        var loudMax = LipSyncTimeline.FromSamples(loud, SampleRateHz).Max(point => point.Lip);

        Assert.True(loudMax > quietMax);
    }

    [Fact]
    public void 首は正面を中心に小さく振れ_発話の両端では正面に戻る()
    {
        var loud = Enumerable.Repeat((short)16000, 1000).ToArray();

        var points = LipSyncTimeline.FromSamples(loud, SampleRateHz);

        var maxOffset = points.Max(point => Math.Abs(point.Yaw - LipSyncTimeline.NeutralYaw));
        Assert.True(maxOffset >= 1 && maxOffset <= LipSyncTimeline.YawSwingAmplitudeDeg);
        Assert.Equal(LipSyncTimeline.NeutralYaw, points[0].Yaw);
        Assert.Equal(LipSyncTimeline.NeutralYaw, points[^1].Yaw);
    }

    [Fact]
    public void サンプルが空なら空の時系列を返す()
    {
        var points = LipSyncTimeline.FromSamples(ReadOnlySpan<short>.Empty, SampleRateHz);

        Assert.Empty(points);
    }
}
