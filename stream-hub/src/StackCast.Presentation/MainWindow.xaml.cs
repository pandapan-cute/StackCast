using System.Windows;
using StackCast.Application;
using StackCast.Domain.Llm;
using StackCast.Domain.StackChan;

namespace StackCast.Presentation;

/// <summary>
/// StackChan の表情と返答生成を手動で試す検証用ウィンドウ。
/// </summary>
public partial class MainWindow : Window
{
    private readonly IStackChanController _stackChan;
    private readonly GenerateReplyUseCase _generateReply;
    private readonly PersonaSettings _persona;
    private readonly List<ConversationTurn> _history = [];

    /// <summary>
    /// 表情の送信先、返答生成、ペルソナ設定を受け取って画面を初期化する。
    /// </summary>
    public MainWindow(IStackChanController stackChan, GenerateReplyUseCase generateReply, PersonaSettings persona)
    {
        _stackChan = stackChan;
        _generateReply = generateReply;
        _persona = persona;
        InitializeComponent();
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
}

