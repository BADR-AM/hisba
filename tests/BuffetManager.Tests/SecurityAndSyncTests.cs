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
}
