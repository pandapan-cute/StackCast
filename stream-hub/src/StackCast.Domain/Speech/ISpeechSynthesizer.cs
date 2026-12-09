using StackCast.Domain.Common;

namespace StackCast.Domain.Speech;

/// <summary>
/// テキストを音声（WAV バイト列）へ変換するポート。実装は Infrastructure で VOICEVOX などを使う。
/// 失敗は例外ではなく <see cref="Result{T}"/> で返す。
/// </summary>
public interface ISpeechSynthesizer
{
    /// <summary>テキストを WAV の音声データへ変換する。</summary>
    /// <param name="text">読み上げるテキスト。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    Task<Result<byte[]>> SynthesizeAsync(string text, CancellationToken cancellationToken);
}
