using StackCast.Application;
using StackCast.Domain.Common;
using StackCast.Domain.Speech;

namespace StackCast.UnitTests.Speech;

public class SpeakTextUseCaseTests
{
    [Fact]
    public async Task 音声合成が失敗したら再生せず合成の段階名を返す()
    {
        var player = new RecordingPlayer();
        var useCase = new SpeakTextUseCase(new FailingSynthesizer(), player);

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
        var useCase = new SpeakTextUseCase(new FixedSynthesizer(wav), player);

        var result = await useCase.ExecuteAsync("テスト", CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(wav, player.LastWav);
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
