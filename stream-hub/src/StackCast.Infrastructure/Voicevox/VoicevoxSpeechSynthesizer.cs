using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Common;
using StackCast.Domain.Speech;

namespace StackCast.Infrastructure.Voicevox;

/// <summary>
/// VOICEVOX Engine の HTTP API で音声合成する <see cref="ISpeechSynthesizer"/> の実装。
/// <c>/audio_query</c> で作った音声クエリを <c>/synthesis</c> へそのまま渡し、WAV を受け取る。
/// </summary>
public sealed class VoicevoxSpeechSynthesizer : ISpeechSynthesizer
{
    private const string Stage = "音声合成";

    private readonly HttpClient _httpClient;
    private readonly string _baseUrl;
    private readonly int _speakerId;
    private readonly ILogger<VoicevoxSpeechSynthesizer> _logger;

    /// <summary>
    /// クライアントを作る。タイムアウトは呼び出し側が渡す <see cref="HttpClient"/> で設定する。
    /// </summary>
    /// <param name="httpClient">HTTP 通信に使うクライアント。</param>
    /// <param name="baseUrl">VOICEVOX Engine の URL（例: http://127.0.0.1:50021）。</param>
    /// <param name="speakerId">使用するスタイル ID。</param>
    /// <param name="logger">ログ出力先。</param>
    public VoicevoxSpeechSynthesizer(HttpClient httpClient, string baseUrl, int speakerId, ILogger<VoicevoxSpeechSynthesizer> logger)
    {
        _httpClient = httpClient;
        _baseUrl = baseUrl.TrimEnd('/');
        _speakerId = speakerId;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Result<byte[]>> SynthesizeAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Result<byte[]>.Failure(Stage, "読み上げるテキストが空です。");
        }

        var query = Uri.EscapeDataString(text);
        var queryResult = await SendAsync(
            HttpMethod.Post,
            $"{_baseUrl}/audio_query?text={query}&speaker={_speakerId}",
            content: null,
            "audio_query",
            cancellationToken);
        if (!queryResult.IsSuccess || queryResult.Value is null)
        {
            return Result<byte[]>.Failure(queryResult.Stage ?? Stage, queryResult.Error ?? "audio_query に失敗しました。");
        }

        var content = new ByteArrayContent(queryResult.Value);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        var wavResult = await SendAsync(
            HttpMethod.Post,
            $"{_baseUrl}/synthesis?speaker={_speakerId}",
            content,
            "synthesis",
            cancellationToken);
        if (!wavResult.IsSuccess || wavResult.Value is null)
        {
            return Result<byte[]>.Failure(wavResult.Stage ?? Stage, wavResult.Error ?? "synthesis に失敗しました。");
        }

        return Result<byte[]>.Success(wavResult.Value);
    }

    /// <summary>
    /// VOICEVOX へ 1 回リクエストし、成功時はレスポンス本文のバイト列を返す。
    /// 接続不可・タイムアウト・HTTP エラーは段階名付きの失敗にする。
    /// </summary>
    private async Task<Result<byte[]>> SendAsync(
        HttpMethod method,
        string url,
        HttpContent? content,
        string step,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("VOICEVOX の {Step} が HTTP {StatusCode} を返しました。", step, (int)response.StatusCode);
                return Result<byte[]>.Failure(Stage, $"{step}: HTTP {(int)response.StatusCode} ({response.StatusCode})");
            }

            return Result<byte[]>.Success(await response.Content.ReadAsByteArrayAsync(cancellationToken));
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "VOICEVOX の {Step} がタイムアウトしました。", step);
            return Result<byte[]>.Failure(Stage, $"{step}: タイムアウトしました。");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "VOICEVOX の {Step} に接続できませんでした。", step);
            return Result<byte[]>.Failure(Stage, "VOICEVOX に接続できません。エンジンが起動しているか確認してください。");
        }
    }
}
