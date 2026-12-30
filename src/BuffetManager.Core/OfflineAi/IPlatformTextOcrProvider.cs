namespace BuffetManager.Core.OfflineAi;

/// <summary>
/// مزوّد قراءة نصوص محلي يعتمد على نظام التشغيل (مثل Windows.Media.Ocr) لتمكين تحليل الفواتير المطبوعة أوفلاين بدون Ollama.
/// </summary>
public interface IPlatformTextOcrProvider
{
    bool IsSupported { get; }

    Task<string?> ExtractTextFromImageAsync(string imagePath, CancellationToken ct = default);
}
