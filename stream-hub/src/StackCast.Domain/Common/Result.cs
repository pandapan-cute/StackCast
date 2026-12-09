namespace StackCast.Domain.Common;

/// <summary>
/// 外部連携の処理結果。失敗時は段階名（例: <c>BLE送信</c>）と原因メッセージを持つ。
/// </summary>
public sealed record Result
{
    private Result(string? stage, string? error)
    {
        Stage = stage;
        Error = error;
    }

    /// <summary>成功したかどうか。</summary>
    public bool IsSuccess => Error is null;

    /// <summary>失敗した段階名。成功時は null。</summary>
    public string? Stage { get; }

    /// <summary>失敗の原因メッセージ。成功時は null。</summary>
    public string? Error { get; }

    /// <summary>成功結果を作る。</summary>
    public static Result Success() => new(null, null);

    /// <summary>失敗結果を作る。</summary>
    /// <param name="stage">失敗した段階名。</param>
    /// <param name="error">原因メッセージ。</param>
    public static Result Failure(string stage, string error) => new(stage, error);
}
