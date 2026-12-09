using System.Buffers.Binary;
using NAudio.Wave;
using StackCast.Domain.Common;
using StackCast.Domain.StackChan;

namespace StackCast.Infrastructure.Audio;

/// <summary>
/// NAudio で 16-bit PCM の WAV を復号し、モノラルに混ぜてから <see cref="LipSyncTimeline"/> で解析する <see cref="ILipSyncAnalyzer"/> の実装。
/// </summary>
public sealed class NAudioWavLipSyncAnalyzer : ILipSyncAnalyzer
{
    private const string Stage = "リップシンク解析";

    /// <inheritdoc />
    public Result<IReadOnlyList<LipSyncPoint>> Analyze(byte[] wavData)
    {
        try
        {
            using var stream = new MemoryStream(wavData);
            using var reader = new WaveFileReader(stream);
            var format = reader.WaveFormat;
            if (format.Encoding != WaveFormatEncoding.Pcm || format.BitsPerSample != 16)
            {
                return Result<IReadOnlyList<LipSyncPoint>>.Failure(Stage, "16-bit PCM 以外の WAV は解析できません。");
            }

            var pcm = new byte[reader.Length];
            var read = reader.Read(pcm, 0, pcm.Length);
            var mono = ToMono(pcm.AsSpan(0, read), format.Channels);
            return Result<IReadOnlyList<LipSyncPoint>>.Success(LipSyncTimeline.FromSamples(mono, format.SampleRate));
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or EndOfStreamException)
        {
            return Result<IReadOnlyList<LipSyncPoint>>.Failure(Stage, $"音声データを解析できませんでした: {ex.Message}");
        }
    }

    /// <summary>インターリーブされた 16-bit サンプルを、チャンネル平均のモノラルへ変換する。</summary>
    private static short[] ToMono(ReadOnlySpan<byte> pcm, int channels)
    {
        var frameCount = pcm.Length / (2 * channels);
        var mono = new short[frameCount];
        for (var frame = 0; frame < frameCount; frame++)
        {
            var sum = 0;
            for (var channel = 0; channel < channels; channel++)
            {
                var offset = (frame * channels + channel) * 2;
                sum += BinaryPrimitives.ReadInt16LittleEndian(pcm[offset..]);
            }

            mono[frame] = (short)(sum / channels);
        }

        return mono;
    }
}
