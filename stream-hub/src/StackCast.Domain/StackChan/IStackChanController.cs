using StackCast.Domain.Common;

namespace StackCast.Domain.StackChan;

/// <summary>
/// StackChan への指示送信のポート。実装は Infrastructure で BLE により行う。
/// 接続が切れても例外を外へ出さず、<see cref="Result"/> で失敗を返す。
/// </summary>
public interface IStackChanController : IAsyncDisposable
{
    /// <summary>表情を切り替える。</summary>
    /// <param name="expression">表示する表情。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    Task<Result> SetExpressionAsync(StackChanExpression expression, CancellationToken cancellationToken);

    /// <summary>発話 1 回分のリップシンク時系列を送信する。発話の先頭から順に並んでいること。</summary>
    /// <param name="points">発話開始からの時系列。</param>
    /// <param name="cancellationToken">キャンセルトークン。</param>
    Task<Result> PlaySpeechLipSyncAsync(IReadOnlyList<LipSyncPoint> points, CancellationToken cancellationToken);
}
