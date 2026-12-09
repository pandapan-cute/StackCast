namespace StackCast.Domain.StackChan;

/// <summary>
/// 16-bit PCM の音量エンベロープから、口の開き具合の時系列 (<see cref="LipSyncPoint"/>) を作る純粋計算。
/// 手順は短時間窓の RMS、移動平均、無音判定、dB 正規化、べき関数の順。android/ の LipSyncCalculator と同じ係数を使う。
/// </summary>
public static class LipSyncTimeline
{
    /// <summary>エンベロープの窓長（ミリ秒）。点の時刻間隔になる。</summary>
    public const int WindowMs = 20;

    /// <summary>首の正面角度（firmware の正面は 90 度）。</summary>
    public const short NeutralYaw = 90;

    /// <summary>発話中の首振りの振れ幅（度）。大きすぎると首が暴れるため小さく保つ。</summary>
    public const double YawSwingAmplitudeDeg = 10.0;

    /// <summary>首振り 1 往復の周期（ミリ秒）。</summary>
    public const double YawSwingPeriodMs = 1600.0;

    /// <summary>発話の頭と終わりで首振りを正面へ滑らかに寄せる時間（ミリ秒）。</summary>
    private const double YawSwingFadeMs = 300.0;

    private const int SmoothingWindowSize = 3;
    private const double SilenceThresholdRms = 0.02;
    private const double MinDb = -40.0;
    private const double NonlinearExponent = 0.7;
    private const double ShortMaxAbs = 32768.0;
    private const double MinRmsFloor = 1e-6;

    /// <summary>
    /// 音声サンプルから口の開き具合の時系列を作る。末尾には口を閉じた点を必ず追加する。
    /// </summary>
    /// <param name="samples">モノラルの 16-bit サンプル。</param>
    /// <param name="sampleRateHz">サンプリング周波数（Hz）。</param>
    /// <returns>発話開始からの時系列。サンプルが空なら空のリスト。</returns>
    public static IReadOnlyList<LipSyncPoint> FromSamples(ReadOnlySpan<short> samples, int sampleRateHz)
    {
        if (samples.IsEmpty || sampleRateHz <= 0)
        {
            return [];
        }

        var samplesPerWindow = Math.Max(1, sampleRateHz * WindowMs / 1000);
        var rawEnvelope = new List<double>();
        for (var start = 0; start < samples.Length; start += samplesPerWindow)
        {
            var end = Math.Min(start + samplesPerWindow, samples.Length);
            rawEnvelope.Add(Rms(samples[start..end]));
        }

        var smoothed = MovingAverage(rawEnvelope, SmoothingWindowSize);
        var endMs = smoothed.Count * WindowMs;
        var points = new List<LipSyncPoint>(smoothed.Count + 1);
        for (var i = 0; i < smoothed.Count; i++)
        {
            var timestampMs = i * WindowMs;
            points.Add(new LipSyncPoint((uint)timestampMs, ToLip(smoothed[i]), YawAt(timestampMs, endMs)));
        }

        // 音声が末尾まで続くと口が開いたままになるため、閉じた点で締める。首は正面に戻す
        points.Add(new LipSyncPoint((uint)endMs, 0, NeutralYaw));
        return points;
    }

    /// <summary>
    /// 発話内の時刻での首の角度。正面を中心に sin で小さく振り、発話の両端は振れ幅を 0 へ戻して正面に収める。
    /// </summary>
    private static short YawAt(int timestampMs, int endMs)
    {
        var fade = Math.Min(1.0, Math.Min(timestampMs, endMs - timestampMs) / YawSwingFadeMs);
        var swing = YawSwingAmplitudeDeg * fade * Math.Sin(2.0 * Math.PI * timestampMs / YawSwingPeriodMs);
        return (short)Math.Round(NeutralYaw + swing);
    }

    private static double Rms(ReadOnlySpan<short> window)
    {
        double sumOfSquares = 0;
        foreach (var sample in window)
        {
            var normalized = sample / ShortMaxAbs;
            sumOfSquares += normalized * normalized;
        }

        return Math.Sqrt(sumOfSquares / window.Length);
    }

    /// <summary>各時点で直前 <paramref name="windowSize"/> 個（自分を含む）の平均を取り、急な変化を抑える。</summary>
    private static List<double> MovingAverage(List<double> values, int windowSize)
    {
        var result = new List<double>(values.Count);
        for (var index = 0; index < values.Count; index++)
        {
            var rangeStart = Math.Max(0, index - windowSize + 1);
            double sum = 0;
            for (var i = rangeStart; i <= index; i++)
            {
                sum += values[i];
            }

            result.Add(sum / (index - rangeStart + 1));
        }

        return result;
    }

    /// <summary>正規化 RMS を口の開き (0〜255) へ変換する。無音は 0、最大振幅は 255 になる。</summary>
    private static byte ToLip(double rms)
    {
        if (rms < SilenceThresholdRms)
        {
            return 0;
        }

        var db = 20.0 * Math.Log10(Math.Max(rms, MinRmsFloor));
        var normalized = Math.Clamp((db - MinDb) / (0.0 - MinDb), 0.0, 1.0);
        var shaped = Math.Pow(normalized, NonlinearExponent);
        return (byte)Math.Round(shaped * byte.MaxValue);
    }
}
