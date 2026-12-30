using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.OfflineAi;
using BuffetManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BuffetManager.Tests;

public class OfflineAiTests
{
    private sealed class FakeLocalAiProvider : ILocalAiProvider
    {
        public bool Available { get; init; }
        public string Reply { get; init; } = string.Empty;
        public string? CapturedUserPrompt { get; private set; }
        public int CapturedImageCount { get; private set; }

        public Task<LocalAiAvailability> CheckAvailabilityAsync(CancellationToken ct = default) =>
            Task.FromResult(Available
                ? new LocalAiAvailability(true, "http://localhost:11434", ["qwen2.5:7b", "qwen2.5vl"])
                : new LocalAiAvailability(false, "http://localhost:11434", Array.Empty<string>(), "Connection refused"));

        public Task<string> CompleteChatAsync(
            string systemPrompt,
            string userPrompt,
            string? modelOverride = null,
            IReadOnlyList<string>? base64Images = null,
            CancellationToken ct = default)
        {
            CapturedUserPrompt = userPrompt;
            CapturedImageCount = base64Images?.Count ?? 0;
            return Task.FromResult(Reply);
        }
    }

    private sealed class FakeOfflineOcrService : IOfflineInvoiceOcrService
    {
        public Task<OfflineOcrExtractionResult> TryExtractInvoiceOfflineAsync(
            string imagePath,
            IReadOnlyList<CatalogItem> catalogItems,
            IReadOnlyList<CatalogItemAlias>? aliases = null,
            IReadOnlyList<ItemCategory>? categories = null,
            CancellationToken ct = default)
        {
            var rawJson = JsonSerializer.Serialize(new
            {
                statementNumber = "OCR-77",
                receiptNumber = (string?)null,
                invoiceDate = "2026-12-16",
                suggestedSupplierName = (string?)null,
                printedTotal = 500,
                handwrittenGrandTotal = (decimal?)null,
                lines = new[]
                {
                    new { itemName = "شيبسي اختبار", quantity = 5m, unitCostPrice = 100m, totalCost = 500m, detectedUnitsPerPack = 1, isLikelyConsumable = false }
                }
            });
            var parsed = GeminiInvoiceScannerService.ParseAndMatchResponse(rawJson, catalogItems, aliases, categories);
            return Task.FromResult(new OfflineOcrExtractionResult(
                true, rawJson, parsed, 82, "FakeOfflineOCR", "تمت القراءة أوفلاين (الثقة 82%) — للمراجعة."));
        }
    }

    [Fact]
    public void ModelManagerService_ManagesConfigAndTempModelFilesSafely()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"HisbaModelMgr_{Guid.NewGuid():N}");
        var modelsDir = Path.Combine(tempRoot, "Models");
        var cfgPath = Path.Combine(tempRoot, "offline-ai.json");
        try
        {
            var mgr = new ModelManagerService(modelsDir, cfgPath);
            var cfg = mgr.LoadConfig();
            cfg.OllamaChatModel = "qwen2.5:3b";
            cfg.EnableOfflineOcrFallback = false;
            mgr.SaveConfig(cfg);

            var reloaded = mgr.LoadConfig();
            Assert.Equal("qwen2.5:3b", reloaded.OllamaChatModel);
            Assert.False(reloaded.EnableOfflineOcrFallback);

            var initialList = mgr.ListManagedModels();
            Assert.Equal(3, initialList.Count);
            Assert.All(initialList, m => Assert.False(m.IsInstalled));

            Directory.CreateDirectory(modelsDir);
            var targetFile = mgr.GetModelFilePath(ManagedModelKind.SileroVad);
            File.WriteAllBytes(targetFile, new byte[4096]);

            var updated = mgr.ListManagedModels().First(m => m.Kind == ManagedModelKind.SileroVad);
            Assert.True(updated.IsInstalled);
            Assert.Equal(4096, mgr.GetTotalDiskUsageBytes());

            Assert.True(mgr.DeleteModel(ManagedModelKind.SileroVad));
            Assert.False(File.Exists(targetFile));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true);
        }
    }

    [Fact]
    public async Task LocalAiAssistantService_PassesReadOnlyContext_AndFallsBackGracefullyOffline()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_localai_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var cycle = await db.TrainingCycles.FirstAsync(c => !c.IsClosed);
                var ledger = new CoreLedgerService(db);
                await ledger.RecordDailySettlementAsync(cycle.Id, DateTime.Today, 3200m, "تقفيل اختبار");
            }

            // 1. Online Ollama mock: sees exact live numbers and does not write anything to DB
            var onlineProvider = new FakeLocalAiProvider
            {
                Available = true,
                Reply = "صافي كاش اليوم هو 3200.00 ج.م."
            };
            var onlineAssistant = new LocalAiAssistantService(factory, onlineProvider);
            var resOnline = await onlineAssistant.AskAsync("كام كاش اليوم؟");
            Assert.True(resOnline.UsedLocalLlm);
            Assert.Equal("qwen2.5:7b", resOnline.ModelUsed);
            Assert.Contains("3200", onlineProvider.CapturedUserPrompt);

            // 2. Offline Ollama fallback: returns grounded Read-Only deterministic summary
            var offlineAssistant = new LocalAiAssistantService(factory, new FakeLocalAiProvider { Available = false });
            var resOffline = await offlineAssistant.AskAsync("ليه كاش اليوم كده؟");
            Assert.False(resOffline.UsedLocalLlm);
            Assert.Contains("3,200.00", resOffline.AnswerText);

            // 3. Catalog count question returns exact active item count
            var resCatalog = await offlineAssistant.AskAsync("عندنا كام صنف");
            Assert.Contains("إجمالي الأصناف النشطة", resCatalog.AnswerText);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task LocalOcr_PrintedReceiptParser_And_OfflineScanQueueFallback_WorkOffline()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_ocr_{Guid.NewGuid():N}.db");
        var imgFile = Path.Combine(Path.GetTempPath(), $"hisba_ocr_img_{Guid.NewGuid():N}.jpg");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            List<CatalogItem> catalog;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                catalog = await db.CatalogItems.AsNoTracking().ToListAsync();
            }

            // 1. Deterministic Arabic receipt text parser
            string receiptText = """
                2026-12-16
                شيبسي ١٠ x ١٢٠ = ١٢٠٠
                بيبسي 5 110 550
                الإجمالي: 1750
                """;
            var parsedTextResult = LocalOcrInvoiceService.ParsePrintedReceiptText(receiptText, catalog);
            Assert.True(parsedTextResult.Success);
            Assert.NotNull(parsedTextResult.Parsed);
            Assert.Equal(2, parsedTextResult.Parsed!.Lines.Count);
            Assert.Equal(1750m, parsedTextResult.Parsed.PrintedTotal);
            Assert.Equal(new DateTime(2026, 12, 16), parsedTextResult.Parsed.InvoiceDate);

            // 2. OfflineScanQueueService falls back to IOfflineInvoiceOcrService when Gemini key is absent
            await File.WriteAllBytesAsync(imgFile, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]);
            var queue = new OfflineScanQueueService(factory, new GeminiInvoiceScannerService(), new FakeOfflineOcrService());
            var job = await queue.EnqueueAsync(imgFile, InvoiceSourceType.Gameya, "اختبار أوفلاين");

            int processed = await queue.ProcessPendingJobsAsync();
            Assert.Equal(1, processed);

            await using var verifyDb = await factory.CreateDbContextAsync();
            var savedJob = await verifyDb.PendingScanJobs.FindAsync(job.Id);
            Assert.NotNull(savedJob);
            Assert.Equal(PendingScanStatus.NeedsReview, savedJob!.Status);
            Assert.Contains("OCR-77", savedJob.RawJsonResult);
        }
        finally
        {
            if (File.Exists(imgFile)) File.Delete(imgFile);
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task VoiceCommandService_ParsesArabicInvoicesAndSettlements_AsHumanReviewDraftOnly()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_voice_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var chips = new CatalogItem
            {
                Name = "شيبسي عائلي ذكي",
                NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("شيبسي عائلي ذكي"),
                DefaultCostPrice = 115m,
                IsActive = true
            };
            db.CatalogItems.Add(chips);
            await db.SaveChangesAsync();

            var catalog = await db.CatalogItems.AsNoTracking().ToListAsync();

            var invDraft = VoiceCommandService.ParseArabicVoiceCommand("فاتورة جمعية عشرين شيبسي عائلي ب 120", catalog);
            Assert.True(invDraft.RequiresHumanReview);
            Assert.Equal(VoiceDraftIntent.InvoiceDraft, invDraft.Intent);
            Assert.Equal(InvoiceSourceType.Gameya, invDraft.SourceTypeHint);
            Assert.Single(invDraft.Lines);
            Assert.Equal(chips.Id, invDraft.Lines[0].MatchedCatalogItemId);
            Assert.Equal(20m, invDraft.Lines[0].Quantity);
            Assert.Equal(120m, invDraft.Lines[0].UnitCostPrice);

            var setDraft = VoiceCommandService.ParseArabicVoiceCommand("تقفيل اليوم ٤٥٠٠", catalog);
            Assert.True(setDraft.RequiresHumanReview);
            Assert.Equal(VoiceDraftIntent.DailySettlementDraft, setDraft.Intent);
            Assert.Equal(4500m, setDraft.SettlementSalesAmount);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    private sealed class FakePlatformTextOcrProvider(string text) : IPlatformTextOcrProvider
    {
        public bool IsSupported => true;
        public Task<string?> ExtractTextFromImageAsync(string imagePath, CancellationToken ct = default)
            => Task.FromResult<string?>(text);
    }

    [Fact]
    public void VoiceCommandService_MergesCompoundArabicNumbers_WithoutBreakingOnWaw()
    {
        var catalog = new List<CatalogItem>
        {
            new()
            {
                Id = 1,
                Name = "شيبسي عائلي ذكي",
                NormalizedName = GeminiInvoiceScannerService.NormalizeArabic("شيبسي عائلي ذكي"),
                DefaultCostPrice = 115m,
                IsActive = true
            }
        };

        var inv1 = VoiceCommandService.ParseArabicVoiceCommand("فاتورة جمعية مية وخمسين كرتونة شيبسي عائلي ذكي", catalog);
        Assert.Equal(VoiceDraftIntent.InvoiceDraft, inv1.Intent);
        Assert.Single(inv1.Lines);
        Assert.Equal(150m, inv1.Lines[0].Quantity);

        var inv2 = VoiceCommandService.ParseArabicVoiceCommand("خمسة وعشرين ونص علب شيبسي عائلي ذكي", catalog);
        Assert.Single(inv2.Lines);
        Assert.Equal(25.5m, inv2.Lines[0].Quantity);

        var set = VoiceCommandService.ParseArabicVoiceCommand("تقفيل اليوم الف وخمسمية", catalog);
        Assert.Equal(VoiceDraftIntent.DailySettlementDraft, set.Intent);
        Assert.Equal(1500m, set.SettlementSalesAmount);
    }

    [Fact]
    public async Task LocalOcrInvoiceService_FallsBackToPlatformWindowsOcr_WhenOllamaOffline()
    {
        var imgFile = Path.Combine(Path.GetTempPath(), $"hisba_winocr_{Guid.NewGuid():N}.jpg");
        try
        {
            await File.WriteAllBytesAsync(imgFile, [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10]);
            var mgr = new ModelManagerService(
                Path.Combine(Path.GetTempPath(), $"m_{Guid.NewGuid():N}"),
                Path.Combine(Path.GetTempPath(), $"c_{Guid.NewGuid():N}.json"));
            var svc = new LocalOcrInvoiceService(
                mgr,
                new FakeLocalAiProvider { Available = false },
                new FakePlatformTextOcrProvider("شيبسي 4 110 440\nالإجمالي 440"));

            var catalog = new List<CatalogItem>
            {
                new() { Id = 10, Name = "شيبسي عائلي", NormalizedName = "شيبسي عائلي", DefaultCostPrice = 110m, IsActive = true }
            };

            var res = await svc.TryExtractInvoiceOfflineAsync(imgFile, catalog);
            Assert.True(res.Success);
            Assert.Contains("Windows OCR", res.EngineLabel);
            Assert.NotNull(res.Parsed);
            Assert.Single(res.Parsed!.Lines);
            Assert.Equal(440m, res.Parsed.Lines[0].TotalCost);
        }
        finally
        {
            if (File.Exists(imgFile)) File.Delete(imgFile);
        }
    }

    [Fact]
    public async Task LocalAiAssistantService_AnswersItemQueries_AndSupportsMultiTurnHistory()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"hisba_histai_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            // Offline item-level deterministic answer
            var offlineAssistant = new LocalAiAssistantService(factory, new FakeLocalAiProvider { Available = false });
            var itemRes = await offlineAssistant.AskAsync("شاي العروسة بكام؟");
            Assert.False(itemRes.UsedLocalLlm);
            Assert.Contains("شاي", itemRes.AnswerText);
            Assert.Contains("تكلفة", itemRes.AnswerText);

            // Multi-turn online provider receives prior turn context + catalog match JSON
            var onlineProvider = new FakeLocalAiProvider { Available = true, Reply = "الكمية كافية." };
            var onlineAssistant = new LocalAiAssistantService(factory, onlineProvider);
            var history = new List<AssistantChatTurn>
            {
                new("user", "شاي العروسة بكام؟"),
                new("assistant", "سعر الشاي 80 ج.م.")
            };
            var followUp = await onlineAssistant.AskAsync("والهامش كام؟", history);
            Assert.True(followUp.UsedLocalLlm);
            Assert.Contains("سعر الشاي 80 ج.م.", onlineProvider.CapturedUserPrompt);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
