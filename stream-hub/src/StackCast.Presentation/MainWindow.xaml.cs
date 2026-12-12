using System.Collections.ObjectModel;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Controls;
using StackCast.Application;
using StackCast.Domain.Comments;
using StackCast.Domain.Llm;
using StackCast.Domain.StackChan;
using StackCast.Domain.Subtitle;

namespace StackCast.Presentation;

/// <summary>
/// StackChan の表情、返答生成、YouTube コメント取得を手動で試す検証用ウィンドウ。
/// </summary>
public partial class MainWindow : Window
{
    private static readonly TimeSpan CommentPollingInterval = TimeSpan.FromSeconds(5);
    private const int MaxCommentLines = 200;
    private const int MaxPendingAutoReplies = 5;
    private const int MaxHistoryTurns = 10;
    private static readonly TimeSpan MaxAutoReplyCommentAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(1);

    private readonly IStackChanController _stackChan;
    private readonly GenerateReplyUseCase _generateReply;
    private readonly SpeakTextUseCase _speakText;
    private readonly ISubtitleSink _subtitles;
    private readonly PersonaSettings _persona;
    private readonly Func<string, ICommentSource?> _createCommentSource;
    private readonly Func<string, ICommentSource?> _createTikTokSource;
    private readonly CommentPollingService _pollingService = new();
    private readonly ObservableCollection<string> _commentLines = [];
    private readonly List<ConversationTurn> _history = [];
    private readonly Channel<LiveComment> _replyQueue = Channel.CreateBounded<LiveComment>(
        new BoundedChannelOptions(MaxPendingAutoReplies)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });
    private readonly CancellationTokenSource _replyCts = new();
    private readonly Task _replyWorker;
    private readonly TimeSpan _idleSpeechInterval;
    private readonly CancellationTokenSource _idleCts = new();
    private readonly Task _idleWorker;

    /// <summary>字幕と音声の再生を 1 件ずつに保つゲート。返答とアイドル発話が同時に話さないようにする。</summary>
    private readonly SemaphoreSlim _speechGate = new(1, 1);

    /// <summary>直近のコメント受信時刻。アイドル発話の待ち時間の起点。</summary>
    private DateTimeOffset _lastCommentAt = DateTimeOffset.UtcNow;

    /// <summary>直近の活動（コメント・入室）の時刻。null は活動がまだ無いことを表す。</summary>
    private DateTimeOffset? _lastActivityAt;

    /// <summary>この時間より前の活動しか無ければ、誰も見ていないとみなしてアイドル発話をしない。</summary>
    private static readonly TimeSpan IdleActivityWindow = TimeSpan.FromMinutes(3);
    private CancellationTokenSource? _youTubeCts;
    private CancellationTokenSource? _tikTokCts;

    /// <summary>
    /// 表情の送信先、返答生成、音声再生、ペルソナ設定、コメント取得元の生成関数を受け取って画面を初期化する。
    /// </summary>
    /// <param name="speakText">返答テキストを音声化して PC から再生するユースケース。</param>
    /// <param name="subtitles">返答とコメントを配信画面（OBS 字幕）へ送る出力先。</param>
    /// <param name="createCommentSource">配信 URL から YouTube コメント取得元を作る。認識できなければ null を返す。</param>
    /// <param name="youtubeWatchUrl">初期表示する配信 URL。</param>
    /// <param name="createTikTokSource">ユーザー名または URL から TikTok コメント取得元を作る。認識できなければ null を返す。</param>
    /// <param name="tikTokUsername">初期表示する TikTok ユーザー名。</param>
    /// <param name="idleSpeechInterval">コメント取得中にこの時間コメントが来なければ独り言を話す。0 以下で無効。</param>
    public MainWindow(
        IStackChanController stackChan,
        GenerateReplyUseCase generateReply,
        SpeakTextUseCase speakText,
        ISubtitleSink subtitles,
        PersonaSettings persona,
        Func<string, ICommentSource?> createCommentSource,
        string youtubeWatchUrl,
        Func<string, ICommentSource?> createTikTokSource,
        string tikTokUsername,
        TimeSpan idleSpeechInterval)
    {
        _stackChan = stackChan;
        _generateReply = generateReply;
        _speakText = speakText;
        _subtitles = subtitles;
        _persona = persona;
        _createCommentSource = createCommentSource;
        _createTikTokSource = createTikTokSource;
        _idleSpeechInterval = idleSpeechInterval;
        InitializeComponent();
        YouTubeUrlTextBox.Text = youtubeWatchUrl;
        TikTokUserTextBox.Text = tikTokUsername;
        CommentList.ItemsSource = _commentLines;
        _replyWorker = RunAutoReplyAsync(_replyQueue.Reader, _replyCts.Token);
        _idleWorker = idleSpeechInterval > TimeSpan.Zero
            ? RunIdleSpeechAsync(_idleCts.Token)
            : Task.CompletedTask;
    }

    /// <summary>
    /// ボタンに対応する表情を StackChan へ送信し、結果を表示する。
    /// </summary>
    private async void OnExpressionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Button { Tag: string tag })
        {
            return;
        }

        var expression = Enum.Parse<StackChanExpression>(tag);
        StatusText.Text = $"{expression} を送信中...";
        var result = await _stackChan.SetExpressionAsync(expression, CancellationToken.None);
        StatusText.Text = result.IsSuccess
            ? $"{expression} を送信しました。"
            : $"失敗: {result.Stage} / {result.Error}";
    }

    /// <summary>
    /// 入力したコメントへの返答を Gemini で生成し、本文を表示して表情を StackChan へ送る。
    /// </summary>
    private async void OnReplyClick(object sender, RoutedEventArgs e)
    {
        var commentText = CommentTextBox.Text.Trim();
        if (commentText.Length == 0)
        {
            StatusText.Text = "コメントを入力してください。";
            return;
        }

        ReplyButton.IsEnabled = false;
        try
        {
            StatusText.Text = "返答を生成中...";
            var comment = new ViewerComment("テスト視聴者", commentText);
            var generated = await _generateReply.ExecuteAsync(_persona, comment, _history, CancellationToken.None);
            if (!generated.IsSuccess || generated.Value is null)
            {
                StatusText.Text = $"失敗: {generated.Stage} / {generated.Error}";
                return;
            }

            var draft = generated.Value;
            ReplyText.Text = draft.Text;
            AddHistory(new ConversationTurn(comment, draft.Text));

            var sent = await _stackChan.SetExpressionAsync(draft.Expression, CancellationToken.None);
            StatusText.Text = sent.IsSuccess
                ? $"返答を生成しました（表情: {draft.Expression}）。"
                : $"返答は生成しましたが表情の送信に失敗: {sent.Stage} / {sent.Error}";

            await PresentReplyAsync(new SubtitleCard("テスト視聴者", commentText, draft.Text), CancellationToken.None);
        }
        finally
        {
            ReplyButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 入力された配信 URL から YouTube コメントの取得を開始する。
    /// </summary>
    private async void OnStartYouTubeClick(object sender, RoutedEventArgs e)
    {
        if (_youTubeCts is not null)
        {
            return;
        }

        var source = _createCommentSource(YouTubeUrlTextBox.Text.Trim());
        if (source is null)
        {
            YouTubeStatusText.Text = "配信 URL または動画 ID を認識できません。";
            return;
        }

        var cts = new CancellationTokenSource();
        _youTubeCts = cts;
        try
        {
            await PollCommentsAsync(source, cts.Token, StartYouTubeButton, StopYouTubeButton, YouTubeStatusText, ShowAndQueueComment);
        }
        finally
        {
            _youTubeCts = null;
            cts.Dispose();
        }
    }

    /// <summary>
    /// YouTube コメントの取得を停止する。
    /// </summary>
    private void OnStopYouTubeClick(object sender, RoutedEventArgs e)
    {
        _youTubeCts?.Cancel();
    }

    /// <summary>
    /// 入力された TikTok ユーザー名または URL からサイドカー経由のコメント取得を開始する。
    /// 取得したコメントは一覧に表示し、順番に Gemini へ送って自動返信する。
    /// </summary>
    private async void OnStartTikTokClick(object sender, RoutedEventArgs e)
    {
        if (_tikTokCts is not null)
        {
            return;
        }

        var source = _createTikTokSource(TikTokUserTextBox.Text.Trim());
        if (source is null)
        {
            TikTokStatusText.Text = "ユーザー名または URL を認識できません。";
            return;
        }

        var cts = new CancellationTokenSource();
        _tikTokCts = cts;
        try
        {
            await PollCommentsAsync(source, cts.Token, StartTikTokButton, StopTikTokButton, TikTokStatusText, ShowAndQueueComment);
        }
        finally
        {
            _tikTokCts = null;
            cts.Dispose();
        }
    }

    /// <summary>
    /// 自動返信キューから配信コメントを 1 件ずつ取り出し、Gemini で返信生成して本文と表情を反映する。
    /// 投稿から時間が経ったコメントは返信しない。ワーカーは 1 つだけで、表情送信の衝突を避ける。
    /// </summary>
    private async Task RunAutoReplyAsync(ChannelReader<LiveComment> comments, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var comment in comments.ReadAllAsync(cancellationToken))
            {
                // 待ち時間が長くなったコメントへ今の話題で返すと不自然なので飛ばす。
                if (DateTimeOffset.UtcNow - comment.ReceivedAt > MaxAutoReplyCommentAge)
                {
                    StatusText.Text = $"{comment.Author} のコメントは古いため返信をスキップしました。";
                    continue;
                }

                if (comment.Kind is CommentKind.Join or CommentKind.Gift)
                {
                    await PresentGreetingAsync(comment, cancellationToken);
                    continue;
                }

                var viewer = new ViewerComment(comment.Author, comment.Text);
                StatusText.Text = $"{comment.Author} への返答を生成中...";
                var generated = await _generateReply.ExecuteAsync(_persona, viewer, _history, cancellationToken);
                if (!generated.IsSuccess || generated.Value is null)
                {
                    StatusText.Text = $"返答生成に失敗: {generated.Stage} / {generated.Error}";
                    continue;
                }

                var draft = generated.Value;
                ReplyText.Text = draft.Text;
                AddHistory(new ConversationTurn(viewer, draft.Text));

                var sent = await _stackChan.SetExpressionAsync(draft.Expression, cancellationToken);
                StatusText.Text = sent.IsSuccess
                    ? $"{comment.Author} への返答を生成しました（表情: {draft.Expression}）。"
                    : $"返答は生成しましたが表情の送信に失敗: {sent.Stage} / {sent.Error}";

                await PresentReplyAsync(new SubtitleCard(comment.Author, comment.Text, draft.Text), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // ウィンドウ終了による正常な中断。
        }
    }

    /// <summary>
    /// 入室・ギフトした視聴者への挨拶（お礼）を今日のテーマ付きで生成し、表情と字幕・音声に反映する。
    /// 会話履歴には入れない（視聴者の発言ではないため）。
    /// </summary>
    private async Task PresentGreetingAsync(LiveComment comment, CancellationToken cancellationToken)
    {
        var isGift = comment.Kind == CommentKind.Gift;
        StatusText.Text = $"{comment.Author} さんへの{(isGift ? "お礼" : "挨拶")}を生成中...";
        var generated = isGift
            ? await _generateReply.GenerateGiftThanksAsync(_persona, comment.Author, comment.Text, cancellationToken)
            : await _generateReply.GenerateJoinGreetingAsync(_persona, comment.Author, cancellationToken);
        if (!generated.IsSuccess || generated.Value is null)
        {
            StatusText.Text = $"{(isGift ? "お礼" : "入室の挨拶")}に失敗: {generated.Stage} / {generated.Error}";
            return;
        }

        var draft = generated.Value;
        ReplyText.Text = draft.Text;
        var sent = await _stackChan.SetExpressionAsync(draft.Expression, cancellationToken);
        StatusText.Text = sent.IsSuccess
            ? $"{comment.Author} さんに{(isGift ? "お礼" : "挨拶")}しました（表情: {draft.Expression}）。"
            : $"{(isGift ? "お礼" : "挨拶")}は生成しましたが表情の送信に失敗: {sent.Stage} / {sent.Error}";

        await PresentReplyAsync(new SubtitleCard(comment.Author, comment.Text, draft.Text), cancellationToken);
    }

    /// <summary>
    /// 返答を字幕に出し、音声を再生する。字幕は次の返答が来るまで残す。字幕の失敗は音声再生を妨げず、状態欄に表示する。
    /// 字幕と音声は共通のゲートで 1 件ずつ扱い、返答とアイドル発話が重ならないようにする。
    /// </summary>
    private async Task PresentReplyAsync(SubtitleCard card, CancellationToken cancellationToken)
    {
        await _speechGate.WaitAsync(cancellationToken);
        try
        {
            var shown = await _subtitles.ShowAsync(card, cancellationToken);
            if (!shown.IsSuccess)
            {
                StatusText.Text = $"字幕の表示に失敗: {shown.Stage} / {shown.Error}";
            }

            StatusText.Text = "返答を音声で再生中...";
            var spoken = await _speakText.ExecuteAsync(card.ReplyText, cancellationToken);
            if (!spoken.IsSuccess)
            {
                StatusText.Text = $"返答は表示しましたが音声に失敗: {spoken.Stage} / {spoken.Error}";
            }
        }
        finally
        {
            _speechGate.Release();
        }
    }

    /// <summary>
    /// コメント取得中に、設定した時間コメントが来なければ今日のテーマで独り言を話す。
    /// 取得を停止している間は待ち時間を数えず、再開した時点から数える。
    /// </summary>
    private async Task RunIdleSpeechAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(IdleCheckInterval, cancellationToken);
                if (!IsCommentFetchRunning)
                {
                    _lastCommentAt = DateTimeOffset.UtcNow;
                    continue;
                }

                if (DateTimeOffset.UtcNow - _lastCommentAt < _idleSpeechInterval)
                {
                    continue;
                }

                // 直近の活動（コメント・入室）が無い、または古い間は誰も見ていないとみなして話さない。
                if (_lastActivityAt is not { } lastActivity || DateTimeOffset.UtcNow - lastActivity > IdleActivityWindow)
                {
                    continue;
                }

                await SpeakIdleAsync(cancellationToken);
                _lastCommentAt = DateTimeOffset.UtcNow;
            }
        }
        catch (OperationCanceledException)
        {
            // ウィンドウ終了による正常な中断。
        }
    }

    /// <summary>
    /// 独り言を生成し、字幕と音声で出す。作者名とコメントは持たないので字幕には本文だけを出す。
    /// </summary>
    private async Task SpeakIdleAsync(CancellationToken cancellationToken)
    {
        StatusText.Text = "アイドル発話を生成中...";
        var generated = await _generateReply.GenerateIdleAsync(_persona, cancellationToken);
        if (!generated.IsSuccess || generated.Value is null)
        {
            StatusText.Text = $"アイドル発話の生成に失敗: {generated.Stage} / {generated.Error}";
            return;
        }

        ReplyText.Text = generated.Value.Text;
        await PresentReplyAsync(new SubtitleCard(null, null, generated.Value.Text), cancellationToken);
    }

    /// <summary>
    /// TikTok コメントの取得を停止する。サイドカーは取得元の破棄で終了する。
    /// </summary>
    private void OnStopTikTokClick(object sender, RoutedEventArgs e)
    {
        _tikTokCts?.Cancel();
    }

    /// <summary>
    /// コメント取得元を定期的にポーリングし、取得したコメントを onComment へ渡す。停止時は取得元を破棄する。
    /// </summary>
    private async Task PollCommentsAsync(
        ICommentSource source,
        CancellationToken cancellationToken,
        System.Windows.Controls.Button startButton,
        System.Windows.Controls.Button stopButton,
        TextBlock statusText,
        Action<LiveComment> onComment)
    {
        startButton.IsEnabled = false;
        stopButton.IsEnabled = true;
        statusText.Text = "コメントを取得中...";

        try
        {
            await _pollingService.RunAsync(
                source,
                CommentPollingInterval,
                onComment,
                error => statusText.Text = $"失敗: {error}",
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // 停止ボタンまたはウィンドウ終了による正常な中断。
        }
        finally
        {
            (source as IDisposable)?.Dispose();
            startButton.IsEnabled = true;
            stopButton.IsEnabled = false;
            statusText.Text = "停止しました。";
        }
    }

    /// <summary>
    /// 会話履歴へ 1 往復を追加し、上限を超えた古い往復を取り除く。
    /// </summary>
    private void AddHistory(ConversationTurn turn)
    {
        _history.Add(turn);
        while (_history.Count > MaxHistoryTurns)
        {
            _history.RemoveAt(0);
        }
    }

    /// <summary>
    /// コメントを一覧の末尾へ追加し、上限を超えた古い行を取り除く。
    /// </summary>
    private void AddComment(LiveComment comment)
    {
        _commentLines.Add($"{comment.Author}: {comment.Text}");
        while (_commentLines.Count > MaxCommentLines)
        {
            _commentLines.RemoveAt(0);
        }

        CommentList.ScrollIntoView(_commentLines[^1]);
    }

    /// <summary>
    /// コメントを一覧に表示し、自動返信キューへ入れる。キューが満杯なら最も古い待ちコメントを捨てる。
    /// </summary>
    private void ShowAndQueueComment(LiveComment comment)
    {
        // 入室は「人がいる」の判定には含めるが、無言の待ち時間のリセットには含めない（発言ではないため）。
        _lastActivityAt = DateTimeOffset.UtcNow;
        if (comment.Kind == CommentKind.Chat)
        {
            _lastCommentAt = DateTimeOffset.UtcNow;
        }

        AddComment(comment);
        _replyQueue.Writer.TryWrite(comment);
    }

    /// <summary>
    /// コメント取得元が動いているかどうか。アイドル発話の待ち時間を数えるかの判定に使う。
    /// </summary>
    private bool IsCommentFetchRunning => _youTubeCts is not null || _tikTokCts is not null;

    /// <summary>
    /// ウィンドウを閉じる際に YouTube と TikTok のコメント取得、自動返信ワーカー、アイドル発話を止める。
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _youTubeCts?.Cancel();
        _tikTokCts?.Cancel();
        _replyQueue.Writer.TryComplete();
        _replyCts.Cancel();
        _idleCts.Cancel();
        base.OnClosed(e);
    }
}

