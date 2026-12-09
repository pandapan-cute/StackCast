using System.Collections.ObjectModel;
using System.Windows;
using StackCast.Application;
using StackCast.Domain.Comments;
using StackCast.Domain.Llm;
using StackCast.Domain.StackChan;

namespace StackCast.Presentation;

/// <summary>
/// StackChan の表情、返答生成、YouTube コメント取得を手動で試す検証用ウィンドウ。
/// </summary>
public partial class MainWindow : Window
{
    private static readonly TimeSpan YouTubePollingInterval = TimeSpan.FromSeconds(5);
    private const int MaxCommentLines = 200;

    private readonly IStackChanController _stackChan;
    private readonly GenerateReplyUseCase _generateReply;
    private readonly PersonaSettings _persona;
    private readonly Func<string, ICommentSource?> _createCommentSource;
    private readonly CommentPollingService _pollingService = new();
    private readonly ObservableCollection<string> _commentLines = [];
    private readonly List<ConversationTurn> _history = [];
    private CancellationTokenSource? _pollingCts;

    /// <summary>
    /// 表情の送信先、返答生成、ペルソナ設定、コメント取得元の生成関数を受け取って画面を初期化する。
    /// </summary>
    /// <param name="createCommentSource">配信 URL から YouTube コメント取得元を作る。認識できなければ null を返す。</param>
    /// <param name="youtubeWatchUrl">初期表示する配信 URL。</param>
    public MainWindow(
        IStackChanController stackChan,
        GenerateReplyUseCase generateReply,
        PersonaSettings persona,
        Func<string, ICommentSource?> createCommentSource,
        string youtubeWatchUrl)
    {
        _stackChan = stackChan;
        _generateReply = generateReply;
        _persona = persona;
        _createCommentSource = createCommentSource;
        InitializeComponent();
        YouTubeUrlTextBox.Text = youtubeWatchUrl;
        CommentList.ItemsSource = _commentLines;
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
            _history.Add(new ConversationTurn(comment, draft.Text));

            var sent = await _stackChan.SetExpressionAsync(draft.Expression, CancellationToken.None);
            StatusText.Text = sent.IsSuccess
                ? $"返答を生成しました（表情: {draft.Expression}）。"
                : $"返答は生成しましたが表情の送信に失敗: {sent.Stage} / {sent.Error}";
        }
        finally
        {
            ReplyButton.IsEnabled = true;
        }
    }

    /// <summary>
    /// 入力された配信 URL から YouTube コメントの取得を開始し、受信したコメントを一覧へ追加する。
    /// </summary>
    private async void OnStartYouTubeClick(object sender, RoutedEventArgs e)
    {
        if (_pollingCts is not null)
        {
            return;
        }

        var source = _createCommentSource(YouTubeUrlTextBox.Text.Trim());
        if (source is null)
        {
            YouTubeStatusText.Text = "配信 URL または動画 ID を認識できません。";
            return;
        }

        _pollingCts = new CancellationTokenSource();
        var cts = _pollingCts;
        StartYouTubeButton.IsEnabled = false;
        StopYouTubeButton.IsEnabled = true;
        YouTubeStatusText.Text = "コメントを取得中...";

        try
        {
            await _pollingService.RunAsync(
                source,
                YouTubePollingInterval,
                AddComment,
                error => YouTubeStatusText.Text = $"失敗: {error}",
                cts.Token);
        }
        catch (OperationCanceledException)
        {
            // 停止ボタンまたはウィンドウ終了による正常な中断。
        }
        finally
        {
            cts.Dispose();
            if (ReferenceEquals(_pollingCts, cts))
            {
                _pollingCts = null;
            }

            StartYouTubeButton.IsEnabled = true;
            StopYouTubeButton.IsEnabled = false;
            YouTubeStatusText.Text = "停止しました。";
        }
    }

    /// <summary>
    /// YouTube コメントの取得を停止する。
    /// </summary>
    private void OnStopYouTubeClick(object sender, RoutedEventArgs e)
    {
        _pollingCts?.Cancel();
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
    /// ウィンドウを閉じる際に YouTube コメントの取得を止める。
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _pollingCts?.Cancel();
        base.OnClosed(e);
    }
}

