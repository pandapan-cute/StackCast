using StackCast.Domain.Common;
using StackCast.Domain.Speech;
using StackCast.Domain.StackChan;

namespace StackCast.Application;

/// <summary>
/// テキストを音声化して PC から再生するユースケース。合成した音声からリップシンクを作り、再生と同時に StackChan へ送る。
/// リップシンクが失敗しても音声は再生し、失敗は段階名付きで返す。
/// </summary>
public sealed class SpeakTextUseCase
{
    private readonly ISpeechSynthesizer _synthesizer;
    private readonly IAudioPlayer _player;
    private readonly ILipSyncAnalyzer _lipSyncAnalyzer;
    private readonly IStackChanController _stackChan;

    /// <param name="synthesizer">音声合成の実装。</param>
    /// <param name="player">音声再生の実装。</param>
    /// <param name="lipSyncAnalyzer">合成音声からリップシンクを作る実装。</param>
    /// <param name="stackChan">リップシンクを送る StackChan。</param>
    public SpeakTextUseCase(
        ISpeechSynthesizer synthesizer,
        IAudioPlayer player,
        ILipSyncAnalyzer lipSyncAnalyzer,
        IStackChanController stackChan)
    {
        _synthesizer = synthesizer;
        _player = player;
        _lipSyncAnalyzer = lipSyncAnalyzer;
        _stackChan = stackChan;
    }

    /// <summary>
    /// テキストを音声化し、リップシンクを送りながら再生が終わるまで待つ。
    /// 再生の失敗を優先して返し、再生が成功した場合はリップシンクの失敗を返す。
    /// </summary>
    /// <param name="text">読み上げるテキスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    public async Task<Result> ExecuteAsync(string text, CancellationToken cancellationToken)
    {
        var synthesized = await _synthesizer.SynthesizeAsync(text, cancellationToken);
        if (!synthesized.IsSuccess || synthesized.Value is null)
        {
            return Result.Failure(synthesized.Stage ?? "音声合成", synthesized.Error ?? "音声合成に失敗しました。");
        }

        var wav = synthesized.Value;
        var analyzed = _lipSyncAnalyzer.Analyze(wav);
        // 解析は数ミリ秒で終わるため、先に済ませてから再生と送信を同時に始める。
        // StackChan 側は seq 0 を受け取った時刻を発話の 0ms として扱う。
        var lipSync = analyzed.IsSuccess && analyzed.Value is { } points
            ? _stackChan.PlaySpeechLipSyncAsync(points, cancellationToken)
            : Task.FromResult(Result.Failure(analyzed.Stage ?? "リップシンク解析", analyzed.Error ?? "解析に失敗しました。"));

        var played = await _player.PlayAsync(wav, cancellationToken);
        var lipSyncResult = await lipSync;

        return played.IsSuccess ? lipSyncResult : played;
    }
}
