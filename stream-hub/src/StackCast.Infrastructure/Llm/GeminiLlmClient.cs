using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using StackCast.Domain.Common;
using StackCast.Domain.Llm;

namespace StackCast.Infrastructure.Llm;

/// <summary>
/// Gemini API（generateContent）で返答 JSON を取得する <see cref="ILlmClient"/> の実装。
/// API キーはヘッダ <c>x-goog-api-key</c> で送り、URL やログには出さない。
/// </summary>
public sealed class GeminiLlmClient : ILlmClient
{
    private const string Stage = "LLM応答生成";
    private const int MaxOutputTokens = 1024;
    private const string EndpointFormat = "https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent";

    private static readonly string[] ExpressionNames = ["neutral", "happy", "angry", "sad", "doubt", "sleep"];

    private readonly HttpClient _httpClient;
    private readonly string _apiKey;
    private readonly Uri _endpoint;
    private readonly ILogger<GeminiLlmClient> _logger;

    /// <summary>
    /// クライアントを作る。タイムアウトは呼び出し側が渡す <see cref="HttpClient"/> で設定する。
    /// </summary>
    /// <param name="httpClient">HTTP 通信に使うクライアント。</param>
    /// <param name="apiKey">Gemini API キー。空なら呼び出し時に失敗を返す。</param>
    /// <param name="modelName">使用するモデル名。</param>
    /// <param name="logger">ログ出力先。</param>
    public GeminiLlmClient(HttpClient httpClient, string apiKey, string modelName, ILogger<GeminiLlmClient> logger)
    {
        _httpClient = httpClient;
        _apiKey = apiKey;
        _logger = logger;
        _endpoint = new Uri(string.Format(EndpointFormat, Uri.EscapeDataString(modelName)));
    }

    /// <inheritdoc />
    public async Task<Result<string>> GenerateReplyJsonAsync(string prompt, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            return Result<string>.Failure(Stage, "GEMINI_API_KEY が設定されていません。");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = JsonContent.Create(BuildRequestBody(prompt)),
        };
        request.Headers.Add("x-goog-api-key", _apiKey);

        try
        {
            using var response = await _httpClient.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Gemini API が HTTP {StatusCode} を返しました。", (int)response.StatusCode);
                return Result<string>.Failure(Stage, $"HTTP {(int)response.StatusCode} ({response.StatusCode})");
            }

            return ExtractText(body);
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Gemini API の応答を JSON として読めませんでした。");
            return Result<string>.Failure(Stage, "応答の JSON を読めませんでした。");
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Gemini API がタイムアウトしました。");
            return Result<string>.Failure(Stage, "タイムアウトしました。");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Gemini API への通信に失敗しました。");
            return Result<string>.Failure(Stage, $"通信に失敗しました: {ex.Message}");
        }
    }

    /// <summary>
    /// 構造化出力（JSON と表情の enum）を指定したリクエスト本文を作る。
    /// </summary>
    private static object BuildRequestBody(string prompt) => new
    {
        contents = new[] { new { parts = new[] { new { text = prompt } } } },
        generationConfig = new
        {
            maxOutputTokens = MaxOutputTokens,
            responseMimeType = "application/json",
            responseSchema = new
            {
                type = "OBJECT",
                properties = new
                {
                    reply = new { type = "STRING" },
                    expression = new { type = "STRING", @enum = ExpressionNames },
                },
                required = new[] { "reply", "expression" },
            },
        },
    };

    /// <summary>
    /// レスポンスから思考部分（<c>thought: true</c>）を除いた本文を取り出す。
    /// 途中で切れた応答（MAX_TOKENS）と空の応答は失敗とする。
    /// </summary>
    private static Result<string> ExtractText(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        if (!root.TryGetProperty("candidates", out var candidates) || candidates.ValueKind != JsonValueKind.Array || candidates.GetArrayLength() == 0)
        {
            return Result<string>.Failure(Stage, "候補が返されませんでした。");
        }

        var candidate = candidates[0];
        if (candidate.TryGetProperty("finishReason", out var finishReason)
            && finishReason.GetString() == "MAX_TOKENS")
        {
            return Result<string>.Failure(Stage, "応答が最大トークン数で途中終了しました。");
        }

        var text = string.Empty;
        if (candidate.TryGetProperty("content", out var content)
            && content.TryGetProperty("parts", out var parts)
            && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in parts.EnumerateArray())
            {
                if (part.TryGetProperty("thought", out var thought) && thought.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (part.TryGetProperty("text", out var partText) && partText.ValueKind == JsonValueKind.String)
                {
                    text += partText.GetString();
                }
            }
        }

        return string.IsNullOrWhiteSpace(text)
            ? Result<string>.Failure(Stage, "応答本文が空でした。")
            : Result<string>.Success(text);
    }
}
