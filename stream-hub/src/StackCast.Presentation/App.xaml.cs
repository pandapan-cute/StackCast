using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using Microsoft.Extensions.Logging;
using StackCast.Application;
using StackCast.Domain.Comments;
using StackCast.Domain.Llm;
using StackCast.Domain.Subtitle;
using StackCast.Infrastructure.Audio;
using StackCast.Infrastructure.Llm;
using StackCast.Infrastructure.StackChan;
using StackCast.Infrastructure.Subtitle;
using StackCast.Infrastructure.TikTok;
using StackCast.Infrastructure.Voicevox;
using StackCast.Infrastructure.YouTube;

namespace StackCast.Presentation;

/// <summary>
/// アプリの起動と終了を担当する。設定の読み込みと依存関係の組み立て（コンポジションルート）を行う。
/// </summary>
public partial class App : System.Windows.Application
{
    /// <summary>設定ファイルで Gemini のモデル名が空のときに使う既定値。</summary>
    private const string DefaultGeminiModelName = "gemini-3.8-flash";

    /// <summary>Gemini API キーを読む環境変数名。キーはコードや設定ファイルに書かない。</summary>
    private const string GeminiApiKeyEnvironmentVariable = "GEMINI_API_KEY";

    /// <summary>TikTok サイドカーの Node.js 実行ファイルの既定値。</summary>
    private const string DefaultNodeExecutable = "node";

    /// <summary>VOICEVOX Engine の既定の URL。設定ファイルで空のときに使う。</summary>
    private const string DefaultVoiceVoxBaseUrl = "http://127.0.0.1:50021";

    /// <summary>VOICEVOX のスタイル ID の既定値。設定ファイルで省略されたときに使う。</summary>
    private const int DefaultVoiceVoxSpeakerId = 3;

    /// <summary>字幕サーバーの既定のポート番号。OBS のブラウザソースはこのポートを開く。</summary>
    private const int DefaultSubtitlePort = 8765;

    /// <summary>アイドルトークの既定の無コメント待ち時間（秒）。Android 版と同じ 180 秒。</summary>
    private const int DefaultIdleSpeechSeconds = 180;

    private ILoggerFactory? _loggerFactory;
    private StackChanBleClient? _stackChan;
    private LocalSubtitleServer? _subtitleServer;
    private HttpClient? _httpClient;
    private HttpClient? _youtubeHttpClient;
    private HttpClient? _voiceVoxHttpClient;

    /// <summary>
    /// 設定ファイルを読み、StackChan 接続と返答生成を組み立ててメインウィンドウを表示する。
    /// </summary>
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _loggerFactory = LoggerFactory.Create(builder => builder.AddDebug().SetMinimumLevel(LogLevel.Information));

        GenerateReplyUseCase generateReply;
        SpeakTextUseCase speakText;
        PersonaSettings persona;
        ISubtitleSink subtitles;
        var youtubeWatchUrl = string.Empty;
        TikTokSettings? tikTokSettings = null;
        var idleSeconds = DefaultIdleSpeechSeconds;
        try
        {
            var settings = LoadSettings();
            var address = settings.StackChan?.BluetoothAddress;
            if (string.IsNullOrWhiteSpace(address))
            {
                throw new InvalidOperationException("appsettings.json に StackChan:BluetoothAddress がありません。");
            }

            // 字幕サーバーは配信画面（OBS ブラウザソース）用。起動に失敗しても返答と音声の処理は続ける。
            _subtitleServer = new LocalSubtitleServer(
                settings.Subtitle?.Port ?? DefaultSubtitlePort,
                new Logger<LocalSubtitleServer>(_loggerFactory));
            var subtitleStart = _subtitleServer.Start();
            if (!subtitleStart.IsSuccess)
            {
                MessageBox.Show($"字幕サーバーを起動できませんでした。\n{subtitleStart.Error}\n字幕なしで続行します。", "StackCast", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            subtitles = _subtitleServer;

            var stackChan = new StackChanBleClient(address, new Logger<StackChanBleClient>(_loggerFactory));
            _stackChan = stackChan;

            // 接続と LLM の両方に上限時間を設ける。API キーが無くても StackChan 単体の検証は続けられる。
            _httpClient = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) })
            {
                Timeout = TimeSpan.FromSeconds(60),
            };
            var apiKey = Environment.GetEnvironmentVariable(GeminiApiKeyEnvironmentVariable) ?? string.Empty;
            var modelName = string.IsNullOrWhiteSpace(settings.Gemini?.ModelName) ? DefaultGeminiModelName : settings.Gemini.ModelName;
            var llmClient = new GeminiLlmClient(_httpClient, apiKey, modelName, new Logger<GeminiLlmClient>(_loggerFactory));
            generateReply = new GenerateReplyUseCase(llmClient);

            // VOICEVOX Engine が未起動なら音声合成が失敗するだけで、返答と表情の処理は続けられる。
            _voiceVoxHttpClient = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) })
            {
                Timeout = TimeSpan.FromSeconds(30),
            };
            var voiceVoxBaseUrlSetting = settings.VoiceVox?.BaseUrl;
            var voiceVoxBaseUrl = string.IsNullOrWhiteSpace(voiceVoxBaseUrlSetting) ? DefaultVoiceVoxBaseUrl : voiceVoxBaseUrlSetting;
            var speakerId = settings.VoiceVox?.SpeakerId ?? DefaultVoiceVoxSpeakerId;
            var synthesizer = new VoicevoxSpeechSynthesizer(
                _voiceVoxHttpClient,
                voiceVoxBaseUrl,
                speakerId,
                new Logger<VoicevoxSpeechSynthesizer>(_loggerFactory));
            speakText = new SpeakTextUseCase(synthesizer, new NAudioWavPlayer(), new NAudioWavLipSyncAnalyzer(), stackChan);
            persona = ToPersonaSettings(settings.Persona);
            youtubeWatchUrl = settings.YouTube?.WatchUrl ?? string.Empty;
            tikTokSettings = settings.TikTok;
            idleSeconds = settings.IdleSpeech?.Seconds ?? DefaultIdleSpeechSeconds;
        }
        catch (Exception ex) when (ex is IOException or JsonException or ArgumentException or InvalidOperationException)
        {
            MessageBox.Show($"設定の読み込みに失敗しました。\n{ex.Message}", "StackCast", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }

        // YouTube は視聴ページと継続取得を待つため、StackChan や LLM とは別のクライアントと上限時間を使う。
        _youtubeHttpClient = new HttpClient(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        var youtubeHttpClient = _youtubeHttpClient;
        var loggerFactory = _loggerFactory;
        Func<string, ICommentSource?> createYouTubeSource = url =>
        {
            var videoId = YouTubeVideoId.Parse(url);
            return videoId is null
                ? null
                : new YouTubeCommentSource(youtubeHttpClient, videoId, new Logger<YouTubeCommentSource>(loggerFactory));
        };

        // TikTok は Node.js サイドカーを子プロセスとして起動するため、実行ファイルとスクリプトの場所を解決する。
        var tikTokNode = tikTokSettings?.NodeExecutable;
        var nodeExecutable = string.IsNullOrWhiteSpace(tikTokNode) ? DefaultNodeExecutable : tikTokNode;
        var tikTokUsername = tikTokSettings?.Username ?? string.Empty;
        var sidecarScript = FindTikTokSidecarScript();
        Func<string, ICommentSource?> createTikTokSource = input =>
        {
            var username = TikTokUsername.Parse(input);
            return username is null
                ? null
                : new TikTokSidecarCommentSource(username, nodeExecutable, sidecarScript, new Logger<TikTokSidecarCommentSource>(loggerFactory));
        };

        var window = new MainWindow(
            _stackChan,
            generateReply,
            speakText,
            subtitles,
            persona,
            createYouTubeSource,
            youtubeWatchUrl,
            createTikTokSource,
            tikTokUsername,
            TimeSpan.FromSeconds(idleSeconds));
        MainWindow = window;
        window.Show();
    }

    /// <summary>
    /// BLE 接続を解放してからアプリを終了する。
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        if (_stackChan is not null)
        {
            // WinRT の解放待ちが UI スレッドで詰まらないよう、上限時間を設けて待つ。
            _stackChan.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }

        _httpClient?.Dispose();
        _youtubeHttpClient?.Dispose();
        _voiceVoxHttpClient?.Dispose();
        if (_subtitleServer is not null)
        {
            _subtitleServer.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        }

        _loggerFactory?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// 実行ファイルの親ディレクトリをさかのぼって TikTok サイドカーの index.js を探す。
    /// 見つからない場合は実行ディレクトリ直下の想定パスを返し、起動時のエラーとして表示させる。
    /// </summary>
    private static string FindTikTokSidecarScript()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "sidecar", "tiktok", "index.js");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(AppContext.BaseDirectory, "sidecar", "tiktok", "index.js");
    }

    /// <summary>
    /// appsettings.json を読む。
    /// </summary>
    private static AppSettings LoadSettings()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var json = File.ReadAllText(path);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return settings ?? new AppSettings(null, null, null, null, null, null, null, null);
    }

    /// <summary>設定値の欠落を空文字や空リストに置き換えてペルソナ設定を作る。</summary>
    private static PersonaSettings ToPersonaSettings(PersonaSettingsDto? dto) => new(
        dto?.SystemPrompt ?? string.Empty,
        dto?.CharacterSetting ?? string.Empty,
        dto?.EndingRule ?? string.Empty,
        dto?.NgWords ?? [],
        dto?.DailyTheme ?? string.Empty,
        dto?.SubThemes ?? []);

    /// <summary>設定ファイルの最上位構造。</summary>
    private sealed record AppSettings(
        StackChanSettings? StackChan,
        GeminiSettings? Gemini,
        PersonaSettingsDto? Persona,
        YouTubeSettings? YouTube,
        TikTokSettings? TikTok,
        VoiceVoxSettings? VoiceVox,
        SubtitleSettings? Subtitle,
        IdleSpeechSettings? IdleSpeech);

    /// <summary>字幕サーバーの設定。待ち受けポート（省略時 8765）。</summary>
    private sealed record SubtitleSettings(int? Port);

    /// <summary>アイドルトークの設定。コメントがこの秒数来なければ独り言を話す（0 以下で無効）。省略時 180。</summary>
    private sealed record IdleSpeechSettings(int? Seconds);

    /// <summary>VOICEVOX 関連の設定。エンジンの URL とスタイル ID。</summary>
    private sealed record VoiceVoxSettings(string? BaseUrl, int? SpeakerId);

    /// <summary>YouTube 関連の設定。配信 URL は画面でも変更できる。</summary>
    private sealed record YouTubeSettings(string? WatchUrl);

    /// <summary>TikTok 関連の設定。Node.js の実行ファイル名と初期表示するユーザー名。</summary>
    private sealed record TikTokSettings(string? NodeExecutable, string? Username);

    /// <summary>StackChan 関連の設定。</summary>
    private sealed record StackChanSettings(string? BluetoothAddress);

    /// <summary>Gemini 関連の設定。API キーは含めない（環境変数で渡す）。</summary>
    private sealed record GeminiSettings(string? ModelName);

    /// <summary>ペルソナ設定。すべて任意項目。SubThemes は独り言のたびに 1 つ選んで今日のテーマと組み合わせる。</summary>
    private sealed record PersonaSettingsDto(
        string? SystemPrompt,
        string? CharacterSetting,
        string? EndingRule,
        List<string>? NgWords,
        string? DailyTheme,
        List<string>? SubThemes);
}

