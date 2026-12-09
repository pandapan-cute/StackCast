namespace StackCast.Domain.Common;

/// <summary>
/// 値を返す外部連携の処理結果。成功時は <see cref="Value"/> を持ち、失敗時は段階名と原因メッセージを持つ。
/// </summary>
/// <typeparam name="T">成功時に返す値の型。</typeparam>
public sealed record Result<T>
{
    private Result(T? value, string? stage, string? error)
    {
        Value = value;
        Stage = stage;
        Error = error;
    }

    /// <summary>成功したかどうか。</summary>
    public bool IsSuccess => Error is null;

    /// <summary>成功時の値。失敗時は null。</summary>
    public T? Value { get; }

    /// <summary>失敗した段階名。成功時は null。</summary>
    public string? Stage { get; }

    /// <summary>失敗の原因メッセージ。成功時は null。</summary>
    public string? Error { get; }

    /// <summary>成功結果を作る。</summary>
    /// <param name="value">成功時の値。</param>
    public static Result<T> Success(T value) => new(value, null, null);

    /// <summary>失敗結果を作る。</summary>
    /// <param name="stage">失敗した段階名。</param>
    /// <param name="error">原因メッセージ。</param>
    public static Result<T> Failure(string stage, string error) => new(default, stage, error);
}
