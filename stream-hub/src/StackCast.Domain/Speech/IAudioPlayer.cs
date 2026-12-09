using StackCast.Domain.Common;

namespace StackCast.Domain.Speech;

/// <summary>
/// WAV の音声データを PC の既定の出力デバイスで再生し終えるまで待つポート。
/// 実装は Infrastructure で NAudio を使う。キャンセル時は再生を止める。
/// </summary>
public interface IAudioPlayer
{
    /// <summary>WAV データを再生し、再生が終わるまで待つ。</summary>
    /// <param name="wavData">再生する WAV データ。</param>
    /// <param name="cancellationToken">キャンセルトークン。キャンセル時は再生を止める。</param>
    Task<Result> PlayAsync(byte[] wavData, CancellationToken cancellationToken);
}
