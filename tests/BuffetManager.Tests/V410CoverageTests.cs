using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.OfflineAi;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class V410CoverageTests
{
    [Fact]
    public async Task LocalSyncServer_BarcodeEndpoints_AuditDraftWithItems_WebSocket_AndRateLimiting()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV41Sync_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            int firstItemId;
            int secondItemId;
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var items = await db.CatalogItems.OrderBy(c => c.Id).Take(2).ToListAsync();
                firstItemId = items[0].Id;
                secondItemId = items[1].Id;
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";
            using var http = new HttpClient();

            // 1. Bind barcode & query by Arabic-Indic normalized barcode
            using (var bindReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/catalog/bind-barcode"))
            {
                bindReq.Headers.Add("X-Hisba-Token", server.SessionToken);
                bindReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { catalogItemId = firstItemId, barcode = "6221000111223" }),
                    Encoding.UTF8, "application/json");
                var bindResp = await http.SendAsync(bindReq);
                Assert.Equal(HttpStatusCode.OK, bindResp.StatusCode);
            }

            // Binding same barcode to another item returns 409 Conflict
            using (var conflictReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/catalog/bind-barcode"))
            {
                conflictReq.Headers.Add("X-Hisba-Token", server.SessionToken);
                conflictReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { catalogItemId = secondItemId, barcode = "6221000111223" }),
                    Encoding.UTF8, "application/json");
                var conflictResp = await http.SendAsync(conflictReq);
                Assert.Equal(HttpStatusCode.Conflict, conflictResp.StatusCode);
            }

            // Lookup by Arabic-Indic digits
            using (var byBcReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/catalog/by-barcode/{Uri.EscapeDataString("٦٢٢١٠٠٠١١١٢٢٣")}"))
            {
                byBcReq.Headers.Add("X-Hisba-Token", server.SessionToken);
                var byBcResp = await http.SendAsync(byBcReq);
                Assert.Equal(HttpStatusCode.OK, byBcResp.StatusCode);
                var body = await byBcResp.Content.ReadAsStringAsync();
                Assert.Contains("6221000111223", body);
                Assert.Contains("\"found\":true", body);
            }

            // 2. Render synthetic barcode PNG and decode via /api/barcode/decode-image
            var barcodePng = BarcodeService.RenderBarcodePngBytes("6221000111223");
            using (var decReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/barcode/decode-image"))
            {
                decReq.Headers.Add("X-Hisba-Token", server.SessionToken);
                decReq.Content = new StringContent(
                    JsonSerializer.Serialize(new { imageBase64 = $"data:image/png;base64,{Convert.ToBase64String(barcodePng)}" }),
                    Encoding.UTF8, "application/json");
                var decResp = await http.SendAsync(decReq);
                Assert.Equal(HttpStatusCode.OK, decResp.StatusCode);
                var decJson = await decResp.Content.ReadAsStringAsync();
                Assert.Contains("6221000111223", decJson);
            }

            // 3. Audit draft with countedItems succeeds; negative actualFloor is rejected (400)
            using (var negDraft = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/audit-draft"))
            {
                negDraft.Headers.Add("X-Hisba-Token", server.SessionToken);
                negDraft.Content = new StringContent(
                    "{\"actualFloor\":-50,\"notes\":\"خطأ\"}",
                    Encoding.UTF8, "application/json");
                Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(negDraft)).StatusCode);
            }

            using (var itemDraft = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/audit-draft"))
            {
                itemDraft.Headers.Add("X-Hisba-Token", server.SessionToken);
                itemDraft.Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        actualFloor = 500m,
                        notes = "جرد أصناف",
                        countedBy = "كاشير 1",
                        countedItems = new[] { new { catalogItemId = firstItemId, actualQuantity = 3m } }
                    }),
                    Encoding.UTF8, "application/json");
                Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(itemDraft)).StatusCode);
            }

            // 4. WebSocket /ws receives initial JSON state & rejects invalid Origin
            using (var ws = new ClientWebSocket())
            {
                ws.Options.SetRequestHeader("Origin", $"http://127.0.0.1:{server.BoundPort}");
                await ws.ConnectAsync(
                    new Uri($"ws://127.0.0.1:{server.BoundPort}/ws?token={Uri.EscapeDataString(server.SessionToken)}"),
                    CancellationToken.None);
                var buf = new byte[4096];
                var recv = await ws.ReceiveAsync(buf, CancellationToken.None);
                var wsPayload = Encoding.UTF8.GetString(buf, 0, recv.Count);
                Assert.Contains("currentFloor", wsPayload);
                await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
            }

            using (var badOriginWs = new ClientWebSocket())
            {
                badOriginWs.Options.SetRequestHeader("Origin", "http://evil.example.com");
                await Assert.ThrowsAnyAsync<Exception>(() =>
                    badOriginWs.ConnectAsync(
                        new Uri($"ws://127.0.0.1:{server.BoundPort}/ws?token={Uri.EscapeDataString(server.SessionToken)}"),
                        CancellationToken.None));
            }

            // 5. Repeated invalid auth returns 429 TooManyRequests
            HttpStatusCode lastStatus = HttpStatusCode.OK;
            for (int i = 0; i < 25; i++)
            {
                var r = await http.GetAsync($"{baseUrl}/api/status");
                lastStatus = r.StatusCode;
                if (lastStatus == HttpStatusCode.TooManyRequests) break;
            }
            Assert.Equal(HttpStatusCode.TooManyRequests, lastStatus);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task CoreLedger_DeleteOperations_And_ClosedCycleGuard_And_AuditLineDetection()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaV41Delete_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            await using var db = new BuffetDbContext(opts);
            await DatabaseInitializer.EnsureInitializedAsync(db);

            var ledger = new CoreLedgerService(db);
            var cycle = await ledger.GetOrCreateActiveCycleAsync();
            var gameya = await db.Suppliers.FirstAsync(s => s.IsGameya);

            // Save invoice (2 * 50 cost, 2 * 60 sell = 120)
            var inv = new Invoice
            {
                CycleId = cycle.Id,
                SupplierId = gameya.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines =
                {
                    new InvoiceLine { ItemName = "صنف حذف", Quantity = 2m, UnitCostPrice = 50m, PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, UnitSellPrice = 60m }
                }
            };
            await ledger.SaveInvoiceAsync(inv, updateCatalogDefaults: false);

            // Edit invoice keeping exact same totals (1 * 100 cost, 1 * 120 sell = 120) -> AuditLog must still record Update!
            await ledger.SaveInvoiceAsync(new Invoice
            {
                Id = inv.Id,
                CycleId = cycle.Id,
                SupplierId = gameya.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines =
                {
                    new InvoiceLine { ItemName = "صنف حذف", Quantity = 1m, UnitCostPrice = 100m, PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, UnitSellPrice = 120m }
                }
            }, updateCatalogDefaults: false);

            var auditSvc = new AuditLogService(db);
            await auditSvc.RecordAsync(AuditActionType.SecurityAction, nameof(AppSettings), null, cycle.Id, "اختبار تسجيل يدوي");
            var updateLogs = await auditSvc.QueryAsync(new AuditLogFilterDto { ActionType = AuditActionType.Update, EntityType = nameof(Invoice) });
            Assert.NotEmpty(updateLogs);
            Assert.Contains(updateLogs, l => (l.NewValuesJson ?? string.Empty).Contains("LinesModifiedCount"));

            var settlement = await ledger.RecordDailySettlementAsync(cycle.Id, DateTime.Today, 50m);
            var ret = await ledger.RecordReturnAsync(new ReturnRecord
            {
                CycleId = cycle.Id,
                SupplierId = gameya.Id,
                SourceType = ReturnSourceType.Gameya,
                ReturnDate = DateTime.Today,
                Description = "مرتجع اختبار حذف",
                TotalCostReturned = 10m,
                TotalSellReturned = 12m
            });
            var payment = await ledger.RecordGameyaPaymentAsync(new GameyaPayment
            {
                CycleId = cycle.Id,
                PaymentDate = DateTime.Today,
                Amount = 25m,
                PaidFromBuffetCash = true
            });

            await ledger.DeleteGameyaPaymentAsync(payment.Id);
            await ledger.DeleteReturnAsync(ret.Id);
            await ledger.DeleteDailySettlementAsync(settlement.Id);
            await ledger.DeleteInvoiceAsync(inv.Id);

            Assert.Equal(0m, await ledger.ComputeFloorBalanceAsync(cycle.Id));

            var inv2 = new Invoice
            {
                CycleId = cycle.Id,
                SupplierId = gameya.Id,
                SourceType = InvoiceSourceType.Gameya,
                InvoiceDate = DateTime.Today,
                Lines =
                {
                    new InvoiceLine { ItemName = "صنف مقفل", Quantity = 1m, UnitCostPrice = 20m, PricingMode = PricingMode.DirectPrice, UnitsPerPack = 1, UnitSellPrice = 25m }
                }
            };
            await ledger.SaveInvoiceAsync(inv2, updateCatalogDefaults: false);

            // Close cycle and ensure mutations are blocked
            await ledger.CloseCycleWithAuditAsync(cycle.Id, actualClosingFloor: 25m, newCycleName: "دورة تالية");
            await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.RecordDailySettlementAsync(cycle.Id, DateTime.Today, 10m));
            await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.DeleteInvoiceAsync(inv2.Id));
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task AuthEdgeCases_BackupIntegrityCheck_ThermalPreview_And_LocalAiReadOnly()
    {
        // Auth edge cases
        Assert.False(AuthService.VerifyPassword("", "abc", "def"));
        var (h, s) = AuthService.HashPassword("Strong#123");
        Assert.False(AuthService.VerifyPassword("Strong#123", h, "invalid-base64"));
        Assert.False(AuthService.VerifyPassword("Strong#123", "tampered", s));

        // Backup integrity rejection & Thermal preview rendering + pruning
        var tempDir = Path.Combine(Path.GetTempPath(), $"HisbaV41Misc_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var targetDb = Path.Combine(tempDir, "live.db");
            var corruptBak = Path.Combine(tempDir, "corrupt.db");
            await File.WriteAllTextAsync(corruptBak, "NOT A SQLITE DATABASE");
            Assert.ThrowsAny<Exception>(() => BackupService.RestoreBackup(corruptBak, targetDb));

            // Valid backup restore
            var opts = SqliteTestCleanup.CreateFileOptions(targetDb);
            await using (var db = new BuffetDbContext(opts))
                await DatabaseInitializer.EnsureInitializedAsync(db);
            var validBak = BackupService.CreateBackup(targetDb, Path.Combine(tempDir, "bak"), retentionCount: 5);
            SqliteConnection.ClearAllPools();
            BackupService.RestoreBackup(validBak, targetDb);
            Assert.True(File.Exists(targetDb));

            // Thermal print preview PNG bytes
            var png = ThermalPrintService.RenderReceiptPngBytes(new ThermalReceiptData(
                "إيصال اختبار",
                "بوفيه حِسبة",
                "2026-12-22",
                [new ThermalReceiptRow("مبيعات اليوم:", "500.00 ج.م", true)],
                "شكراً"), paperWidthMm: 80);
            Assert.True(png.Length > 500);
            Assert.Equal(0x89, png[0]); // PNG signature

            // LocalAiAssistantService read-only Q&A without creating cycles when none exists
            var emptyDbFile = Path.Combine(tempDir, "empty.db");
            var emptyOpts = SqliteTestCleanup.CreateFileOptions(emptyDbFile);
            var factory = new TestDbContextFactory(emptyOpts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await db.Database.MigrateAsync();
            }
            var assistant = new LocalAiAssistantService(
                factory,
                new OllamaLocalAiProvider(new ModelManagerService(Path.Combine(tempDir, "Models"), Path.Combine(tempDir, "ai.json"))));
            var ans = await assistant.AskAsync("كم صافي الربح؟");
            Assert.False(string.IsNullOrWhiteSpace(ans.AnswerText));
            await using (var checkDb = await factory.CreateDbContextAsync())
            {
                Assert.Equal(0, await checkDb.TrainingCycles.CountAsync());
            }
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(Path.Combine(tempDir, "live.db"));
            SqliteTestCleanup.DeleteSqliteDatabase(Path.Combine(tempDir, "empty.db"));
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
        }
    }
}
