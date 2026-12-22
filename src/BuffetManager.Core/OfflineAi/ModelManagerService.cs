using System.Text.Json;
using Whisper.net.Ggml;

namespace BuffetManager.Core.OfflineAi;

public enum ManagedModelKind
{
    WhisperTiny = 0,
    WhisperBase = 1,
    SileroVad = 2
}

public sealed record ManagedAiModelInfo(
    ManagedModelKind Kind,
    string Id,
    string DisplayName,
    string FileName,
    string Description,
    long EstimatedSizeMb,
    bool IsInstalled,
    long ActualSizeBytes,
    string FullPath);

public sealed record ModelDownloadProgress(
    string ModelId,
    long BytesDownloaded,
    long? TotalBytes,
    double Percent);

public sealed class OfflineAiConfig
{
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string OllamaChatModel { get; set; } = "qwen2.5:7b";
    public string OllamaVisionModel { get; set; } = "qwen2.5vl";
    public ManagedModelKind SelectedWhisperModel { get; set; } = ManagedModelKind.WhisperBase;
    public bool EnableOfflineOcrFallback { get; set; } = true;
}

/// <summary>
/// إدارة تنزيل وحذف والتحقق من نماذج الذكاء الاصطناعي الاختيارية داخل %LocalAppData%\Hisba\Models\.
/// </summary>
public sealed class ModelManagerService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _modelsRoot;
    private readonly string _configPath;

    public ModelManagerService(string? modelsRootOverride = null, string? configPathOverride = null)
    {
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        _modelsRoot = string.IsNullOrWhiteSpace(modelsRootOverride)
            ? Path.Combine(localApp, "Hisba", "Models")
            : modelsRootOverride;

        _configPath = string.IsNullOrWhiteSpace(configPathOverride)
            ? Path.Combine(localApp, "BuffetManager", "offline-ai-settings.json")
            : configPathOverride;
    }

    public string ModelsDirectory => _modelsRoot;

    public OfflineAiConfig LoadConfig()
    {
        try
        {
            if (!File.Exists(_configPath))
                return new OfflineAiConfig();
            return JsonSerializer.Deserialize<OfflineAiConfig>(File.ReadAllText(_configPath)) ?? new OfflineAiConfig();
        }
        catch
        {
            return new OfflineAiConfig();
        }
    }

    public void SaveConfig(OfflineAiConfig config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_configPath)!);
        var endpoint = string.IsNullOrWhiteSpace(config.OllamaEndpoint)
            ? "http://localhost:11434"
            : config.OllamaEndpoint.Trim().TrimEnd('/');
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var parsedEndpoint) ||
            (parsedEndpoint.Scheme != Uri.UriSchemeHttp && parsedEndpoint.Scheme != Uri.UriSchemeHttps))
        {
            endpoint = "http://localhost:11434";
        }

        var clean = new OfflineAiConfig
        {
            OllamaEndpoint = endpoint,
            OllamaChatModel = string.IsNullOrWhiteSpace(config.OllamaChatModel) ? "qwen2.5:7b" : config.OllamaChatModel.Trim(),
            OllamaVisionModel = string.IsNullOrWhiteSpace(config.OllamaVisionModel) ? "qwen2.5vl" : config.OllamaVisionModel.Trim(),
            SelectedWhisperModel = config.SelectedWhisperModel,
            EnableOfflineOcrFallback = config.EnableOfflineOcrFallback
        };
        File.WriteAllText(_configPath, JsonSerializer.Serialize(clean, JsonOptions));
    }

    public IReadOnlyList<ManagedAiModelInfo> ListManagedModels()
    {
        return
        [
            BuildInfo(ManagedModelKind.WhisperTiny, "whisper-tiny", "نموذج Whisper Tiny (عربي/سريع)", "ggml-tiny.bin",
                "خفيف ومناسب للأجهزة ذات الذاكرة المحدودة (~75 MB).", 75),
            BuildInfo(ManagedModelKind.WhisperBase, "whisper-base", "نموذج Whisper Base (عربي أدق)", "ggml-base.bin",
                "دقة أفضل للغة العربية والعامية المصرية (~142 MB).", 142),
            BuildInfo(ManagedModelKind.SileroVad, "silero-vad", "كاشف الصمت الصوتي (Silero VAD)", "ggml-silero-v5.1.2.bin",
                "فصل فترات الصمت وتحسين دقة التفريغ الصوتي (~2 MB).", 2)
        ];
    }

    public string GetModelFilePath(ManagedModelKind kind) => kind switch
    {
        ManagedModelKind.WhisperTiny => Path.Combine(_modelsRoot, "ggml-tiny.bin"),
        ManagedModelKind.WhisperBase => Path.Combine(_modelsRoot, "ggml-base.bin"),
        ManagedModelKind.SileroVad => Path.Combine(_modelsRoot, "ggml-silero-v5.1.2.bin"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public async Task<string> DownloadModelAsync(
        ManagedModelKind kind,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        Directory.CreateDirectory(_modelsRoot);
        string destPath = GetModelFilePath(kind);
        string tmpPath = destPath + $".{Guid.NewGuid():N}.tmp";

        var meta = ListManagedModels().First(m => m.Kind == kind);
        long approxTotal = meta.EstimatedSizeMb * 1024L * 1024L;

        try
        {
            await using var srcStream = kind switch
            {
                ManagedModelKind.WhisperTiny => await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Tiny, cancellationToken: ct),
                ManagedModelKind.WhisperBase => await WhisperGgmlDownloader.Default.GetGgmlModelAsync(GgmlType.Base, cancellationToken: ct),
                ManagedModelKind.SileroVad => await WhisperGgmlDownloader.Default.GetGgmlSileroVadModelAsync(Enum.GetValues<SileroVadType>().Last(), ct),
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };

            await using (var dst = File.Create(tmpPath))
            {
                var buffer = new byte[81920];
                long totalRead = 0;
                int read;
                while ((read = await srcStream.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    totalRead += read;
                    double pct = approxTotal > 0 ? Math.Min(99.9, (totalRead * 100.0) / approxTotal) : 0;
                    progress?.Report(new ModelDownloadProgress(meta.Id, totalRead, approxTotal, Math.Round(pct, 1)));
                }
            }

            var fileInfo = new FileInfo(tmpPath);
            if (!fileInfo.Exists || fileInfo.Length < 4096)
                throw new InvalidDataException("ملف النموذج المنزل تالف أو غير مكتمل.");

            File.Move(tmpPath, destPath, overwrite: true);
            progress?.Report(new ModelDownloadProgress(meta.Id, fileInfo.Length, fileInfo.Length, 100.0));
            return destPath;
        }
        catch
        {
            if (File.Exists(tmpPath))
                try { File.Delete(tmpPath); } catch { }
            throw;
        }
    }

    public bool DeleteModel(ManagedModelKind kind)
    {
        var path = GetModelFilePath(kind);
        if (!File.Exists(path))
            return false;
        File.Delete(path);
        return true;
    }

    public long GetTotalDiskUsageBytes() =>
        Directory.Exists(_modelsRoot)
            ? Directory.EnumerateFiles(_modelsRoot, "*.bin", SearchOption.TopDirectoryOnly).Sum(f => new FileInfo(f).Length)
            : 0L;

    private ManagedAiModelInfo BuildInfo(
        ManagedModelKind kind,
        string id,
        string name,
        string fileName,
        string description,
        long estMb)
    {
        var fullPath = Path.Combine(_modelsRoot, fileName);
        var exists = File.Exists(fullPath) && new FileInfo(fullPath).Length > 1024;
        long bytes = exists ? new FileInfo(fullPath).Length : 0L;
        return new ManagedAiModelInfo(kind, id, name, fileName, description, estMb, exists, bytes, fullPath);
    }
}
