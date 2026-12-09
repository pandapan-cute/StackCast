using StackCast.Domain.Common;

namespace StackCast.Domain.StackChan;

/// <summary>
/// 合成済みの音声から、リップシンク時系列を作るポート。実装は Infrastructure で WAV を復号して行う。
/// </summary>
public interface ILipSyncAnalyzer
{
    /// <summary>WAV データを解析し、発話開始からのリップシンク時系列を返す。</summary>
    /// <param name="wavData">解析する WAV データ。</param>
    Result<IReadOnlyList<LipSyncPoint>> Analyze(byte[] wavData);
}
