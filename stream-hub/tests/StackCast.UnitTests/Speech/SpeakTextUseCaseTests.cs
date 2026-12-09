using StackCast.Application;
using StackCast.Domain.Common;
using StackCast.Domain.Speech;
using StackCast.Domain.StackChan;

namespace StackCast.UnitTests.Speech;

public class SpeakTextUseCaseTests
{
    [Fact]
    public async Task 音声合成が失敗したら再生せず合成の段階名を返す()
    {
        var player = new RecordingPlayer();
        var useCase = new SpeakTextUseCase(new FailingSynthesizer(), player, new FixedAnalyzer(), new RecordingStackChan());

        var result = await useCase.ExecuteAsync("テスト", CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal("音声合成", result.Stage);
        Assert.Equal(0, player.PlayCount);
    }

    [Fact]
    public async Task 合成したWAVを再生する()
    {
        var wav = new byte[] { 1, 2, 3 };
        var player = new RecordingPlayer();
        var useCase = new SpeakTextUseCase(new FixedSynthesizer(wav), player, new FixedAnalyzer(), new RecordingStackChan());

        var result = await useCase.ExecuteAsync("テスト", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(wav, player.LastWav);
    }

    [Fact]
    public async Task 解析したリップシンクをStackChanへ送る()
    {
        var points = new[] { new LipSyncPoint(0, 200, 90), new LipSyncPoint(20, 0, 90) };
        var stackChan = new RecordingStackChan();
        var useCase = new SpeakTextUseCase(new FixedSynthesizer([1]), new RecordingPlayer(), new FixedAnalyzer(points), stackChan);

        var result = await useCase.ExecuteAsync("テスト", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(points, stackChan.LastPoints);
    }

    [Fact]
    public async Task リップシンクが失敗しても音声は再生し_解析の段階名を返す()
    {
        var player = new RecordingPlayer();
        var stackChan = new RecordingStackChan();
        var useCase = new SpeakTextUseCase(new FixedSynthesizer([1]), player, new FailingAnalyzer(), stackChan);

        var result = await useCase.ExecuteAsync("テスト", CancellationToken.None);

        Assert.Equal(1, player.PlayCount);
        Assert.Null(stackChan.LastPoints);
        Assert.Equal("リップシンク解析", result.Stage);
    }

    private sealed class FailingSynthesizer : ISpeechSynthesizer
    {
        public Task<Result<byte[]>> SynthesizeAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult(Result<byte[]>.Failure("音声合成", "失敗"));
    }

    private sealed class FixedSynthesizer(byte[] wav) : ISpeechSynthesizer
    {
        public Task<Result<byte[]>> SynthesizeAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult(Result<byte[]>.Success(wav));
    }

    private sealed class FixedAnalyzer(IReadOnlyList<LipSyncPoint>? points = null) : ILipSyncAnalyzer
    {
        public Result<IReadOnlyList<LipSyncPoint>> Analyze(byte[] wavData) =>
            Result<IReadOnlyList<LipSyncPoint>>.Success(points ?? []);
    }

    private sealed class FailingAnalyzer : ILipSyncAnalyzer
    {
        public Result<IReadOnlyList<LipSyncPoint>> Analyze(byte[] wavData) =>
            Result<IReadOnlyList<LipSyncPoint>>.Failure("リップシンク解析", "失敗");
    }

    private sealed class RecordingStackChan : IStackChanController
    {
        public IReadOnlyList<LipSyncPoint>? LastPoints { get; private set; }

        public Task<Result> SetExpressionAsync(StackChanExpression expression, CancellationToken cancellationToken) =>
            Task.FromResult(Result.Success());

        public Task<Result> PlaySpeechLipSyncAsync(IReadOnlyList<LipSyncPoint> points, CancellationToken cancellationToken)
        {
            LastPoints = points;
            return Task.FromResult(Result.Success());
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class RecordingPlayer : IAudioPlayer
    {
        public int PlayCount { get; private set; }

        public byte[]? LastWav { get; private set; }

        public Task<Result> PlayAsync(byte[] wavData, CancellationToken cancellationToken)
        {
            PlayCount++;
            LastWav = wavData;
            return Task.FromResult(Result.Success());
        }
    }
}
