using StackCast.Domain.Common;
using StackCast.Domain.Speech;

namespace StackCast.Application;

/// <summary>
/// テキストを音声化して PC から再生するユースケース。合成と再生を順に行い、失敗した段階名を返す。
/// </summary>
public sealed class SpeakTextUseCase
{
    private readonly ISpeechSynthesizer _synthesizer;
    private readonly IAudioPlayer _player;

    /// <param name="synthesizer">音声合成の実装。</param>
    /// <param name="player">音声再生の実装。</param>
    public SpeakTextUseCase(ISpeechSynthesizer synthesizer, IAudioPlayer player)
    {
        _synthesizer = synthesizer;
        _player = player;
    }

    /// <summary>テキストを音声化し、再生が終わるまで待つ。</summary>
    /// <param name="text">読み上げるテキスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result> ExecuteAsync(string text, CancellationToken cancellationToken)
    {
        var synthesized = await _synthesizer.SynthesizeAsync(text, cancellationToken);
        if (!synthesized.IsSuccess || synthesized.Value is null)
        {
            return Result.Failure(synthesized.Stage ?? "音声合成", synthesized.Error ?? "音声合成に失敗しました。");
        }

        return await _player.PlayAsync(synthesized.Value, cancellationToken);
    }
}
