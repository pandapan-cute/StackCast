using StackCast.Domain.Comments;

namespace StackCast.Application;

/// <summary>
/// 配信元を一定間隔で取得し、受信済みのコメントを除いて通知する。
/// 取得に失敗しても停止せず、次の周期で再試行する。
/// </summary>
public sealed class CommentPollingService
{
    /// <summary>
    /// キャンセルされるまでポーリングを続ける。キャンセル時は <see cref="OperationCanceledException"/> が出る。
    /// </summary>
    /// <param name="source">コメントの配信元。</param>
    /// <param name="interval">取得間隔。</param>
    /// <param name="onComment">新しいコメントの通知（受信順）。</param>
    /// <param name="onError">取得失敗の通知。段階名と原因を含む。</param>
    /// <param name="cancellationToken">停止に使うトークン。</param>
    public async Task RunAsync(
        ICommentSource source,
        TimeSpan interval,
        Action<LiveComment> onComment,
        Action<string> onError,
        CancellationToken cancellationToken)
    {
        var emittedKeys = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var result = await source.FetchNewCommentsAsync(cancellationToken);
            if (result.IsSuccess)
            {
                foreach (var comment in result.Value ?? Array.Empty<LiveComment>())
                {
                    // 配信元が同じコメントを複数回返しても一度だけ通知する。
                    if (emittedKeys.Add($"{comment.Platform}:{comment.Id}"))
                    {
                        onComment(comment);
                    }
                }
            }
            else
            {
                onError($"{result.Stage}: {result.Error}");
            }

            await Task.Delay(interval, cancellationToken);
        }
    }
}
