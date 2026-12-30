using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BuffetManager.Core.OfflineAi;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Controls;

public sealed record AssistantMessageVm(
    string SenderLabel,
    string MetaLabel,
    string Body,
    Brush SenderBrush,
    Brush BubbleBg,
    Brush BubbleBorder);

public partial class AskHisbaDialog : FluentWindow
{
    private readonly LocalAiAssistantService _assistant;
    private readonly ILocalAiProvider _provider;
    private readonly ObservableCollection<AssistantMessageVm> _messages = new();
    private readonly List<AssistantChatTurn> _history = new();
    private bool _isAsking;

    public AskHisbaDialog(LocalAiAssistantService assistant, ILocalAiProvider provider)
    {
        _assistant = assistant;
        _provider = provider;
        InitializeComponent();
        MessagesList.ItemsSource = _messages;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        QuestionBox.Focus();
        try
        {
            var avail = await _provider.CheckAvailabilityAsync();
            ProviderBadgeText.Text = avail.IsOllamaReachable && avail.InstalledModels.Count > 0
                ? $"Ollama متصل ({avail.InstalledModels[0]})"
                : "وضع القراءة المحلية الفوري";
        }
        catch
        {
            ProviderBadgeText.Text = "وضع القراءة المحلية الفوري";
        }
    }

    private void QuickChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string q)
        {
            QuestionBox.Text = q;
            _ = SubmitQuestionAsync();
        }
    }

    private void QuestionBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _ = SubmitQuestionAsync();
        }
    }

    private void Send_Click(object sender, RoutedEventArgs e) => _ = SubmitQuestionAsync();

    private void ClearChat_Click(object sender, RoutedEventArgs e)
    {
        if (_isAsking) return;
        _messages.Clear();
        _history.Clear();
        QuestionBox.Focus();
    }

    private async Task SubmitQuestionAsync()
    {
        var q = QuestionBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(q) || _isAsking)
            return;

        _isAsking = true;
        SendBtn.IsEnabled = false;
        QuestionBox.Text = string.Empty;

        _messages.Add(new AssistantMessageVm(
            SenderLabel: "أنت",
            MetaLabel: DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture),
            Body: q,
            SenderBrush: ResolveBrush("AccentCyanBrush", Colors.DeepSkyBlue),
            BubbleBg: ResolveBrush("CardBgBrush", Color.FromRgb(17, 24, 39)),
            BubbleBorder: ResolveBrush("AccentCyanBrush", Colors.DeepSkyBlue)));
        ChatScroll.ScrollToEnd();

        try
        {
            var ans = await _assistant.AskAsync(q, _history);
            _history.Add(new AssistantChatTurn("user", q));
            _history.Add(new AssistantChatTurn("assistant", ans.AnswerText));
            while (_history.Count > 12)
                _history.RemoveAt(0);

            _messages.Add(new AssistantMessageVm(
                SenderLabel: "حِسبة",
                MetaLabel: $"{ans.ModelUsed} • {ans.ReadOnlyDataTimestamp}",
                Body: ans.AnswerText,
                SenderBrush: ResolveBrush("AccentEmeraldBrush", Color.FromRgb(16, 185, 129)),
                BubbleBg: ResolveBrush("GreenKpiBgBrush", Color.FromArgb(40, 16, 185, 129)),
                BubbleBorder: ResolveBrush("AccentEmeraldBrush", Color.FromRgb(16, 185, 129))));
        }
        catch (Exception ex)
        {
            _messages.Add(new AssistantMessageVm(
                SenderLabel: "حِسبة",
                MetaLabel: "خطأ",
                Body: $"تعذر معالجة السؤال: {ex.Message}",
                SenderBrush: ResolveBrush("AccentRedBrush", Color.FromRgb(248, 113, 113)),
                BubbleBg: ResolveBrush("CardBgBrush", Color.FromRgb(17, 24, 39)),
                BubbleBorder: ResolveBrush("AccentRedBrush", Color.FromRgb(248, 113, 113))));
        }
        finally
        {
            ChatScroll.ScrollToEnd();
            _isAsking = false;
            SendBtn.IsEnabled = true;
            QuestionBox.Focus();
        }
    }

    private Brush ResolveBrush(string resourceKey, Color fallbackColor) =>
        TryFindResource(resourceKey) as Brush ?? new SolidColorBrush(fallbackColor);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
