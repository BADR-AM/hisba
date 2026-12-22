using BuffetManager.Core.Data;
using BuffetManager.Core.Models;
using BuffetManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace BuffetManager.Tests;

public class SecurityAndSyncTests
{
    [Fact]
    public void AuthService_HashAndVerify_WorksCorrectly()
    {
        var (hash, salt) = AuthService.HashPassword("Officer@2026");
        Assert.True(AuthService.VerifyPassword("Officer@2026", hash, salt));
        Assert.False(AuthService.VerifyPassword("WrongPass", hash, salt));
    }

    [Fact]
    public void SecretProtectionService_EncryptsAndDecrypts_CurrentUserDpapi()
    {
        var raw = "AIzaSyTestSecretKey_123456";
        var cipher = SecretProtectionService.Protect(raw);

        Assert.NotEqual(raw, cipher);
        Assert.True(SecretProtectionService.IsProtected(cipher));
        Assert.Equal(raw, SecretProtectionService.Unprotect(cipher));
        Assert.Null(SecretProtectionService.Protect("   "));
        Assert.Equal("plain-legacy", SecretProtectionService.Unprotect("plain-legacy"));
    }

    [Fact]
    public async Task LocalSyncServer_EnforcesSessionToken_And_InvalidatesOnRegenerate()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaSyncTest_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            Assert.True(server.IsRunning);
            Assert.True(server.BoundPort > 0);
            Assert.False(string.IsNullOrWhiteSpace(server.SessionToken));
            Assert.Contains($"token={Uri.EscapeDataString(server.SessionToken)}", server.SyncPageUrl);

            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            // Unauthenticated requests must be rejected with 401
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/hisba-sync")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/status")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/metrics")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/transactions")).StatusCode);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/sync")).StatusCode);

            // QR page accessible via ?token=
            var pageResp = await http.GetAsync($"{baseUrl}/hisba-sync?token={Uri.EscapeDataString(server.SessionToken)}");
            Assert.Equal(System.Net.HttpStatusCode.OK, pageResp.StatusCode);
            var html = await pageResp.Content.ReadAsStringAsync();
            Assert.Contains("HISBA", html);
            Assert.Contains("X-Hisba-Token", html);

            // Authenticated API calls with X-Hisba-Token
            using var statusReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/status");
            statusReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var statusMsg = await http.SendAsync(statusReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, statusMsg.StatusCode);
            Assert.Contains("currentFloor", await statusMsg.Content.ReadAsStringAsync());

            using var metricsReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/metrics");
            metricsReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var metricsMsg = await http.SendAsync(metricsReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, metricsMsg.StatusCode);
            Assert.Contains("currentGameyaDebt", await metricsMsg.Content.ReadAsStringAsync());

            using var txReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/transactions");
            txReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var txMsg = await http.SendAsync(txReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, txMsg.StatusCode);
            Assert.Contains("invoices", await txMsg.Content.ReadAsStringAsync());

            using var postReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/mobile-inbox");
            postReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            postReq.Content = new StringContent(
                "{\"note\":\"فاتورة جمعية تجربة\",\"sourceType\":1,\"sender\":\"جوال الكاشير\"}",
                System.Text.Encoding.UTF8,
                "application/json");
            var postResp = await http.SendAsync(postReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, postResp.StatusCode);

            await using (var dbCheck = await factory.CreateDbContextAsync())
            {
                var saved = await dbCheck.MobileInboxItems.FirstOrDefaultAsync();
                Assert.NotNull(saved);
                Assert.Equal("فاتورة جمعية تجربة", saved.Note);
            }

            // Regenerating token invalidates old sessions immediately
            var oldToken = server.SessionToken;
            server.RegenerateSessionToken();
            Assert.NotEqual(oldToken, server.SessionToken);

            using var staleReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync");
            staleReq.Headers.Add("X-Hisba-Token", oldToken);
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.SendAsync(staleReq)).StatusCode);

            using var freshReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/sync");
            freshReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(freshReq)).StatusCode);
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task WalMode_And_ConcurrentSyncWithInvoiceSave_SucceedsWithoutLocking()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaWalTest_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);

            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
                var conn = db.Database.GetDbConnection();
                if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA journal_mode;";
                var mode = (await cmd.ExecuteScalarAsync())?.ToString();
                Assert.Equal("wal", mode, ignoreCase: true);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            var writeTasks = new List<Task>();
            for (int i = 0; i < 6; i++)
            {
                int idx = i;
                writeTasks.Add(Task.Run(async () =>
                {
                    await using var db = await factory.CreateDbContextAsync();
                    var acct = new AccountingService(db);
                    var cycle = await acct.GetOrCreateActiveCycleAsync();
                    var sup = await db.Suppliers.FirstAsync(s => s.IsGameya);
                    await acct.SaveInvoiceAsync(new Invoice
                    {
                        CycleId = cycle.Id,
                        SupplierId = sup.Id,
                        SourceType = InvoiceSourceType.Gameya,
                        InvoiceDate = DateTime.Today,
                        StatementNumber = $"CONC-{idx}",
                        Lines = new List<InvoiceLine>
                        {
                            new()
                            {
                                ItemName = "صنف تزامن",
                                Quantity = 2m,
                                UnitCostPrice = 50m,
                                PricingMode = PricingMode.DirectPrice,
                                UnitsPerPack = 1,
                                UnitSellPrice = 60m
                            }
                        }
                    });
                }));

                writeTasks.Add(Task.Run(async () =>
                {
                    using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync");
                    req.Headers.Add("X-Hisba-Token", server.SessionToken);
                    req.Content = new StringContent(
                        $"{{\"note\":\"تزامن {idx}\",\"sourceType\":1}}",
                        System.Text.Encoding.UTF8,
                        "application/json");
                    var res = await http.SendAsync(req);
                    Assert.Equal(System.Net.HttpStatusCode.OK, res.StatusCode);
                }));
            }

            await Task.WhenAll(writeTasks);

            await using var verifyDb = await factory.CreateDbContextAsync();
            Assert.Equal(6, await verifyDb.Invoices.CountAsync());
            Assert.Equal(6, await verifyDb.MobileInboxItems.CountAsync());
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }

    [Fact]
    public async Task MobilePwa_ServesAssets_Catalog_AuditDraft_AndRejectsOversizedUpload()
    {
        var dbFile = Path.Combine(Path.GetTempPath(), $"HisbaPwaTest_{Guid.NewGuid():N}.db");
        try
        {
            var opts = SqliteTestCleanup.CreateFileOptions(dbFile);
            var factory = new TestDbContextFactory(opts);
            await using (var db = await factory.CreateDbContextAsync())
            {
                await DatabaseInitializer.EnsureInitializedAsync(db);
            }

            using var server = new LocalSyncServerService(factory);
            server.Start(0);
            using var http = new HttpClient();
            var baseUrl = $"http://127.0.0.1:{server.BoundPort}";

            // PWA shell & manifest
            var manifest = await http.GetStringAsync($"{baseUrl}/hisba-sync/manifest.json");
            Assert.Contains("\"dir\": \"rtl\"", manifest);
            var sw = await http.GetStringAsync($"{baseUrl}/hisba-sync/sw.js");
            Assert.Contains("CACHE_NAME", sw);
            Assert.Matches(@"hisba-pwa-v\d+\.\d+\.\d+", sw);
            var shellSection = sw.Split("];")[0];
            Assert.DoesNotContain("'/hisba-sync/'", shellSection);
            Assert.Contains("url.pathname === '/hisba-sync/'", sw);

            var pwaHtml = await http.GetStringAsync($"{baseUrl}/hisba-sync?token={Uri.EscapeDataString(server.SessionToken)}");
            Assert.Contains("localStorage", pwaHtml);
            Assert.DoesNotContain("sessionStorage", pwaHtml);

            // Malformed JSON must return 400 Bad Request
            using var badJsonReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/mobile-inbox");
            badJsonReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            badJsonReq.Content = new StringContent("{ invalid json", System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.SendAsync(badJsonReq)).StatusCode);

            // /api/catalog requires token
            Assert.Equal(System.Net.HttpStatusCode.Unauthorized, (await http.GetAsync($"{baseUrl}/api/catalog")).StatusCode);
            using var catReq = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/api/catalog?q={Uri.EscapeDataString("شاي")}");
            catReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            var catResp = await http.SendAsync(catReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, catResp.StatusCode);
            Assert.Contains("شاي", await catResp.Content.ReadAsStringAsync());

            // Oversized image (> 5 MB) must be rejected with 413
            var oversizedBytes = new byte[(5 * 1024 * 1024) + 512];
            var bigB64 = Convert.ToBase64String(oversizedBytes);
            using var bigReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/invoice-photo");
            bigReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            bigReq.Content = new StringContent(
                $"{{\"note\":\"كبير\",\"sourceType\":1,\"imageBase64\":\"data:image/jpeg;base64,{bigB64}\"}}",
                System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(System.Net.HttpStatusCode.RequestEntityTooLarge, (await http.SendAsync(bigReq)).StatusCode);

            // Valid invoice-photo with enqueueAi=true creates MobileInboxItem + PendingScanJob
            var tinyB64 = Convert.ToBase64String(new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 });
            using var okPhotoReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/invoice-photo");
            okPhotoReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            okPhotoReq.Content = new StringContent(
                $"{{\"note\":\"فاتورة PWA\",\"sourceType\":1,\"enqueueAi\":true,\"imageBase64\":\"data:image/jpeg;base64,{tinyB64}\"}}",
                System.Text.Encoding.UTF8, "application/json");
            var okPhotoResp = await http.SendAsync(okPhotoReq);
            Assert.Equal(System.Net.HttpStatusCode.OK, okPhotoResp.StatusCode);

            // Audit draft saves as IsDraft=true without distorting live FloorBalance
            using var draftReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/sync/audit-draft");
            draftReq.Headers.Add("X-Hisba-Token", server.SessionToken);
            draftReq.Content = new StringContent(
                "{\"actualFloor\":12500,\"notes\":\"جرد مسودة\",\"countedBy\":\"جوال الكاشير\"}",
                System.Text.Encoding.UTF8, "application/json");
            Assert.Equal(System.Net.HttpStatusCode.OK, (await http.SendAsync(draftReq)).StatusCode);

            await using var checkDb = await factory.CreateDbContextAsync();
            Assert.Equal(1, await checkDb.PendingScanJobs.CountAsync());
            var draft = await checkDb.InventoryAudits.FirstOrDefaultAsync(a => a.IsDraft);
            Assert.NotNull(draft);
            Assert.Equal(12500m, draft.ActualFloor);

            // Companion MobileInboxItem created for audit draft should be marked processed immediately
            var draftInboxItem = await checkDb.MobileInboxItems
                .OrderByDescending(m => m.Id)
                .FirstOrDefaultAsync(m => m.Note != null && m.Note.Contains("مسودة جرد"));
            Assert.NotNull(draftInboxItem);
            Assert.True(draftInboxItem!.IsProcessed);

            // Ensure draft did not alter ComputeFloorBalanceAsync
            var acct = new AccountingService(checkDb);
            var cycle = await acct.GetOrCreateActiveCycleAsync();
            Assert.Equal(0m, await acct.ComputeFloorBalanceAsync(cycle.Id));
        }
        finally
        {
            SqliteTestCleanup.DeleteSqliteDatabase(dbFile);
        }
    }
}
