using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BuffetManager.App.Helpers;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.OfflineAi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace BuffetManager.App.Controls;

public partial class VoiceDraftDialog : FluentWindow
{
    private readonly IDbContextFactory<BuffetDbContext> _dbFactory;
    private readonly VoiceCommandService _voiceService;
    private WinMmAudioRecorder? _recorder;
    private List<CatalogItem> _catalog = new();
    private List<CatalogItemAlias> _aliases = new();

    public VoiceCommandDraft? AcceptedDraft { get; private set; }

    public VoiceDraftDialog(IDbContextFactory<BuffetDbContext> dbFactory, VoiceCommandService voiceService)
    {
        _dbFactory = dbFactory;
        _voiceService = voiceService;
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += (_, _) => _recorder?.Dispose();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync();
            _catalog = await db.CatalogItems.AsNoTracking().Where(c => c.IsActive).ToListAsync();
            _aliases = await db.CatalogItemAliases.AsNoTracking().ToListAsync();

            var hasModel = _voiceService.GetInstalledWhisperModelPath() != null;
            var hasVad = _voiceService.GetInstalledVadModelPath() != null;
            if (!hasModel)
                StatusText.Text = "تنبيه: نموذج Whisper غير مثبت بعد (نزّله من الإعدادات للتسجيل الصوتي، أو اكتب الجملة للاختبار).";
            else if (hasVad)
                StatusText.Text = "جاهز — Whisper العربي + Silero VAD لقَصّ الصمت مفعّلان.";
        }
        catch (Exception ex)
        {
            BuffetManager.Core.Services.AppLogger.LogWarning("VoiceDraftDialog.Load", ex.Message);
            StatusText.Text = $"تعذر تحميل الكتالوج: {ex.Message}";
        }
    }

    private async void RecordToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder is { IsRecording: true })
        {
            RecordToggleBtn.IsEnabled = false;
            RecordToggleBtn.Content = "⏳ جاري التفريغ الصوتي...";
            StatusText.Text = "جاري معالجة الصوت عبر Whisper العربي...";
            try
            {
                var samples = _recorder.StopAndGetPcm16Samples();
                _recorder.Dispose();
                _recorder = null;

                if (samples.Length == 0)
                {
                    StatusText.Text = "لم يتم التقاط أي صوت — تأكد من الميكروفون.";
                    return;
                }

                var transcript = await _voiceService.TranscribePcm16MonoAsync(samples);
                TranscriptBox.Text = transcript;
                ParseTranscript(transcript);
                StatusText.Text = string.IsNullOrWhiteSpace(transcript)
                    ? "لم يظهر كلام واضح — حاول الاقتراب من الميكروفون."
                    : "تم التفريغ الصوتي بنجاح — راجع المسودة أدناه.";
            }
            catch (Exception ex)
            {
                StatusText.Text = $"تعذر التفريغ الصوتي: {ex.Message}";
            }
            finally
            {
                RecordToggleBtn.IsEnabled = true;
                RecordToggleBtn.Content = "🎤 بدء التسجيل الصوتي";
                RecordToggleBtn.Appearance = ControlAppearance.Primary;
            }
            return;
        }

        if (_voiceService.GetInstalledWhisperModelPath() == null)
        {
            StatusText.Text = "يلزم تنزيل نموذج Whisper من الإعدادات ← الموبايل والذكاء الاصطناعي أولاً.";
            return;
        }

        try
        {
            _recorder = new WinMmAudioRecorder();
            _recorder.Start();
            RecordToggleBtn.Content = "⏹ إيقاف وتحويل الصوت";
            RecordToggleBtn.Appearance = ControlAppearance.Danger;
            StatusText.Text = "جاري التسجيل... تحدث بوضوح ثم اضغط إيقاف.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"تعذر بدء التسجيل: {ex.Message}";
            _recorder?.Dispose();
            _recorder = null;
        }
    }

    private async void PickWaveFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "اختر ملف صوتي WAV (16kHz)",
            Filter = "WAV Audio|*.wav"
        };
        if (dlg.ShowDialog() != true) return;

        StatusText.Text = "جاري تفريغ الملف الصوتي عبر Whisper...";
        try
        {
            await using var fs = File.OpenRead(dlg.FileName);
            var transcript = await _voiceService.TranscribeWaveStreamAsync(fs);
            TranscriptBox.Text = transcript;
            ParseTranscript(transcript);
            StatusText.Text = "تم تفريغ الملف الصوتي بنجاح — راجع المسودة.";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"تعذر تفريغ الملف: {ex.Message}";
        }
    }

    private void TranscriptBox_TextChanged(object sender, TextChangedEventArgs e) =>
        ParseTranscript(TranscriptBox.Text);

    private void ParseNow_Click(object sender, RoutedEventArgs e) =>
        ParseTranscript(TranscriptBox.Text);

    private void ParseTranscript(string? text)
    {
        var draft = VoiceCommandService.ParseArabicVoiceCommand(text ?? string.Empty, _catalog, _aliases);
        AcceptedDraft = draft.Intent == VoiceDraftIntent.Unknown ? null : draft;
        DraftSummaryText.Text = draft.Summary;
        ParsedLinesGrid.ItemsSource = draft.Lines;
        ApplyDraftBtn.IsEnabled = AcceptedDraft != null;
    }

    private void ApplyDraft_Click(object sender, RoutedEventArgs e)
    {
        if (AcceptedDraft == null) return;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        AcceptedDraft = null;
        DialogResult = false;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Cancel_Click(sender, e);
            e.Handled = true;
        }
    }
}
