using System.IO;
using NAudio;
using NAudio.Wave;
using StackCast.Domain.Common;
using StackCast.Domain.Speech;

namespace StackCast.Infrastructure.Audio;

/// <summary>
/// NAudio で WAV を既定の出力デバイスから再生する <see cref="IAudioPlayer"/> の実装。
/// 再生ごとに出力デバイスを開いて閉じる。キャンセル時は再生を止めて例外を投げる。
/// </summary>
public sealed class NAudioWavPlayer : IAudioPlayer
{
    private const string Stage = "音声再生";

    /// <inheritdoc />
    public async Task<Result> PlayAsync(byte[] wavData, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = new MemoryStream(wavData);
            using var reader = new WaveFileReader(stream);
            using var output = new WaveOutEvent();
            var completion = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);
            output.PlaybackStopped += (_, args) => completion.TrySetResult(
                args.Exception is null
                    ? Result.Success()
                    : Result.Failure(Stage, $"再生に失敗しました: {args.Exception.Message}"));

            // 再生はスレッド非同期で進むため、キャンセル時は Stop で止めて PlaybackStopped を発生させる。
            using var registration = cancellationToken.Register(() => output.Stop());
            output.Init(reader);
            output.Play();

            var result = await completion.Task;
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception ex) when (ex is InvalidDataException or MmException)
        {
            return Result.Failure(Stage, $"音声データを再生できませんでした: {ex.Message}");
        }
    }
}
