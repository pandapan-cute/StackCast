using StackCast.Application;
using StackCast.Domain.Comments;
using StackCast.Domain.Common;

namespace StackCast.UnitTests.Comments;

public class CommentPollingServiceTests
{
    [Fact]
    public async Task 重複したコメントは一度だけ通知し_失敗後も取得を続ける()
    {
        using var cts = new CancellationTokenSource();
        var source = new ScriptedSource(cts,
            Result<IReadOnlyList<LiveComment>>.Success([Comment("1"), Comment("2")]),
            Result<IReadOnlyList<LiveComment>>.Failure("YouTubeコメント取得", "タイムアウトしました。"),
            Result<IReadOnlyList<LiveComment>>.Success([Comment("2"), Comment("3")]));
        var received = new List<string>();
        var errors = new List<string>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new CommentPollingService().RunAsync(
                source,
                TimeSpan.Zero,
                comment => received.Add(comment.Id),
                errors.Add,
                cts.Token));

        Assert.Equal(["1", "2", "3"], received);
        Assert.Single(errors);
        Assert.StartsWith("YouTubeコメント取得", errors[0]);
    }

    private static LiveComment Comment(string id) =>
        new(CommentPlatform.YouTube, id, "viewer", "text", DateTimeOffset.UnixEpoch);

    /// <summary>用意した結果を順に返す。結果が尽きたらキャンセルする。</summary>
    private sealed class ScriptedSource(CancellationTokenSource cts, params Result<IReadOnlyList<LiveComment>>[] results)
        : ICommentSource
    {
        private int _index;

        public CommentPlatform Platform => CommentPlatform.YouTube;

        public Task<Result<IReadOnlyList<LiveComment>>> FetchNewCommentsAsync(CancellationToken cancellationToken)
        {
            if (_index >= results.Length)
            {
                cts.Cancel();
                throw new OperationCanceledException(cancellationToken);
            }

            return Task.FromResult(results[_index++]);
        }
    }
}
