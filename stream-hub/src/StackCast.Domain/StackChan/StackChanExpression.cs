namespace StackCast.Domain.StackChan;

/// <summary>
/// StackChan に表示させる表情。値はファームウェアの表情 ID と一致させる。
/// </summary>
public enum StackChanExpression : byte
{
    /// <summary>通常（待機画面）</summary>
    Neutral = 0,

    /// <summary>喜び</summary>
    Happy = 1,

    /// <summary>怒り</summary>
    Angry = 2,

    /// <summary>悲しみ</summary>
    Sad = 3,

    /// <summary>疑問</summary>
    Doubt = 4,

    /// <summary>睡眠</summary>
    Sleep = 5,
}
