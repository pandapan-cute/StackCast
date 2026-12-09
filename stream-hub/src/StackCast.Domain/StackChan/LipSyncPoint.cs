namespace StackCast.Domain.StackChan;

/// <summary>
/// 発話中のリップシンク 1 点。<paramref name="TimestampMs"/> は発話開始からの経過ミリ秒。
/// </summary>
/// <param name="TimestampMs">発話開始からの時刻（ミリ秒）。</param>
/// <param name="Lip">口の開き具合（0 が閉じ、255 が全開）。</param>
/// <param name="Yaw">首の左右角度。</param>
public readonly record struct LipSyncPoint(uint TimestampMs, byte Lip, short Yaw);
