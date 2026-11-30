using System.Net;
using System.Security.Claims;
using System.Text.Json;
using MerdasGold.Features.Authentication.Entities;
using MerdasGold.Features.Customers;
using MerdasGold.Features.Customers.Services;
using MerdasGold.Features.Orders.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Sms.Entities;
using MerdasGold.Features.Sms.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MerdasGold.Tests;

[Trait("Category", "Database")]
public sealed class SmsSqlTests
{
    [CommerceSqlFact]
    public async Task MigrationCreatesDisabledSingletonAndMatchesCurrentModel()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Factory.CreateDbContext();
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.Single(await db.Set<SmsSettings>().ToListAsync());
        Assert.Empty(await db.Set<SmsMessage>().ToListAsync());
        // The fixture enables SMS only after verifying the migration defaults.
        db.Add(new SmsSettings { Id = 2 });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [CommerceSqlFact]
    public async Task UnverifiedOrInvalidAccountMobilesCannotCreateSalesMessages()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Factory.CreateDbContext();
        var user = await db.Users.SingleAsync();
        user.PhoneNumberConfirmed = false;
        await db.SaveChangesAsync();
        await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = user.Id });
        user.PhoneNumberConfirmed = true; user.PhoneNumber = "invalid";
        await db.SaveChangesAsync();
        await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = user.Id });
        await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "missing-customer" });
        await db.SaveChangesAsync();
        Assert.Empty(await db.Set<SmsMessage>().ToListAsync());
    }

    [CommerceSqlFact]
    public async Task ProviderRejectionAndTimeoutArePersistedWithoutAutomaticResend()
    {
        foreach (var timeout in new[] { false, true })
        {
            await using var fixture = await Fixture.CreateAsync();
            fixture.Http.Error = timeout ? new TaskCanceledException() : null;
            fixture.Http.Response = "{\"status\":101,\"message\":\"test-secret\"}";
            await using (var db = fixture.Factory.CreateDbContext())
            {
                await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "customer" });
                await db.SaveChangesAsync();
            }
            await fixture.Processor().ProcessAsync(default);
            await fixture.Processor().ProcessAsync(default);
            await using var check = fixture.Factory.CreateDbContext();
            var message = await check.Set<SmsMessage>().SingleAsync();
            Assert.Equal(timeout ? SmsState.Uncertain : SmsState.Rejected, message.State);
            Assert.Null(message.ProviderMessageId);
            Assert.NotNull(message.AttemptedUtc);
            Assert.Equal("30001234", message.SenderLine);
            Assert.DoesNotContain("test-secret", message.Result);
            Assert.Equal(1, fixture.Http.Calls);
        }
    }

    [CommerceSqlFact]
    public async Task PausedQueueResumesWithCurrentSavedCredentialsAndSenderLine()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "customer" });
            var settings = await db.Set<SmsSettings>().SingleAsync();
            settings.Enabled = false;
            await db.SaveChangesAsync();
        }
        await fixture.Processor().ProcessAsync(default);
        Assert.Equal(0, fixture.Http.Calls);
        var saved = await fixture.Admin().LoadAsync();
        saved.Enabled = true; saved.SenderLine = "30009999";
        await fixture.Admin().SaveAsync(saved, "replacement-key");
        await fixture.Processor().ProcessAsync(default);
        Assert.Equal("replacement-key", fixture.Http.Key);
        Assert.Contains("30009999", fixture.Http.Body);
        await using var check = fixture.Factory.CreateDbContext();
        var message = await check.Set<SmsMessage>().SingleAsync();
        Assert.Equal(SmsState.Accepted, message.State);
        Assert.Equal("30009999", message.SenderLine);
    }

    [CommerceSqlFact]
    public async Task OtpSwitchIsIndependentOfSalesAndUnauthorizedUsersCannotManageSms()
    {
        await using var fixture = await Fixture.CreateAsync();
        var customer = fixture.Admin(false);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => customer.SaveAsync(new SmsSettings(), "test-secret"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => customer.HistoryAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => customer.CheckConnectionAsync());
        var admin = fixture.Admin();
        var input = await admin.LoadAsync();
        input.OtpEnabled = false;
        await admin.SaveAsync(input, null);
        var otp = new SmsIrProvider(fixture.Factory, fixture.Secrets, fixture.Gateway);
        await Assert.ThrowsAsync<InvalidOperationException>(() => otp.Send("09121234567", "OTP: 123456"));
        Assert.Equal(0, fixture.Http.Calls);
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "customer" });
            await db.SaveChangesAsync();
        }
        await fixture.Processor().ProcessAsync(default);
        Assert.Equal(1, fixture.Http.Calls);
    }

    [CommerceSqlFact]
    public async Task CaptureIsTransactionalAndUsesVerifiedAccountMobileWithUniqueEventKey()
    {
        await using var fixture = await Fixture.CreateAsync();
        var order = new Order { CustomerId = "customer", Mobile = "09129999999", Number = "MG-123" };
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await SalesSmsQueue.CaptureAsync(db, order);
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        await using var check = fixture.Factory.CreateDbContext();
        Assert.Empty(await check.Set<SmsMessage>().ToListAsync());
        await SalesSmsQueue.CaptureAsync(check, order); await check.SaveChangesAsync();
        var message = Assert.Single(await check.Set<SmsMessage>().AsNoTracking().ToListAsync());
        Assert.Equal("09121234567", message.Mobile);
        Assert.Equal(SmsState.Queued, message.State);
        Assert.Contains("MG-123", message.Body);
        await SalesSmsQueue.CaptureAsync(check, order);
        await Assert.ThrowsAsync<DbUpdateException>(() => check.SaveChangesAsync());
    }

    [CommerceSqlFact]
    public async Task ConcurrentProcessorsClaimOnlyOnceAndLeaveAmbiguousMessagesUnsentOnRestart()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using (var db = fixture.Factory.CreateDbContext())
        {
            await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "customer", Number = "MG-123" });
            db.Add(new SmsMessage { EventKey = "crashed", Mobile = "09121234567", Body = "old", State = SmsState.Processing,
                CreatedUtc = DateTime.UtcNow.AddHours(-1), AttemptedUtc = DateTime.UtcNow.AddMinutes(-6) });
            await db.SaveChangesAsync();
        }
        await Task.WhenAll(fixture.Processor().ProcessAsync(default), fixture.Processor().ProcessAsync(default));
        await fixture.Processor().ProcessAsync(default);
        Assert.Equal(1, fixture.Http.Calls);
        await using var check = fixture.Factory.CreateDbContext();
        var messages = await check.Set<SmsMessage>().OrderBy(x => x.Id).ToListAsync();
        Assert.Single(messages, x => x.State == SmsState.Accepted && x.ProviderMessageId == 123);
        Assert.Single(messages, x => x.State == SmsState.Uncertain && x.EventKey == "crashed");
    }

    [CommerceSqlFact]
    public async Task SettingsAreAuthorizedEncryptedAndVersionedAndRealOtpUsesSameLine()
    {
        await using var fixture = await Fixture.CreateAsync();
        var service = fixture.Admin();
        var input = await service.LoadAsync();
        Assert.Equal("configured", input.ProtectedApiKey);
        input.SenderLine = "30009999";
        await service.SaveAsync(input, "replacement-key");
        await using var db = fixture.Factory.CreateDbContext();
        var stored = await db.Set<SmsSettings>().AsNoTracking().SingleAsync();
        Assert.DoesNotContain("replacement-key", stored.ProtectedApiKey);
        Assert.Equal("replacement-key", fixture.Secrets.Unprotect(stored.ProtectedApiKey));
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SaveAsync(input, null));
        input.SenderLine = "30008888";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => service.SaveAsync(input, null));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Admin(false).LoadAsync());
        await new SmsIrProvider(fixture.Factory, fixture.Secrets, fixture.Gateway).Send("09121234567", "OTP: 123456");
        Assert.Equal(1, fixture.Http.Calls);
        Assert.Contains("30009999", fixture.Http.Body);
        Assert.Equal("replacement-key", fixture.Http.Key);
        Assert.Empty(await db.Set<SmsMessage>().ToListAsync()); // OTP content is never persisted.
        var latest = await service.LoadAsync(); latest.Enabled = false;
        await service.SaveAsync(latest, "");
        Assert.Equal("replacement-key", fixture.Secrets.Unprotect((await db.Set<SmsSettings>().AsNoTracking().SingleAsync()).ProtectedApiKey));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new SmsIrProvider(fixture.Factory, fixture.Secrets, fixture.Gateway).Send("09121234567", "OTP"));
        Assert.Equal(1, fixture.Http.Calls);
    }

    [CommerceSqlFact]
    public async Task AdminCanTestSavedCredentialsBeforeEnablingAutomaticSms()
    {
        await using var fixture = await Fixture.CreateAsync();
        var admin = fixture.Admin();
        var settings = await admin.LoadAsync();
        settings.Enabled = false;
        settings.SenderLine = "";
        await admin.SaveAsync(settings, null);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => fixture.Admin(false).SendTestAsync("09121234567"));
        await Assert.ThrowsAsync<ArgumentException>(() => admin.SendTestAsync("09121234567"));

        settings = await admin.LoadAsync();
        settings.SenderLine = "30009999";
        await admin.SaveAsync(settings, "replacement-key");
        await Assert.ThrowsAsync<ArgumentException>(() => admin.SendTestAsync("invalid"));
        Assert.Equal(0, fixture.Http.Calls);

        SmsGatewayResult result = await admin.SendTestAsync("+989121234567");
        Assert.True(result.Accepted);
        Assert.Equal(123L, result.MessageId);
        Assert.Equal(1, fixture.Http.Calls);
        Assert.Equal("replacement-key", fixture.Http.Key);
        using JsonDocument payload = JsonDocument.Parse(fixture.Http.Body);
        Assert.Equal(30009999L, payload.RootElement.GetProperty("lineNumber").GetInt64());
        Assert.Equal("09121234567", payload.RootElement.GetProperty("mobiles")[0].GetString());
        Assert.Contains("آزمایش", payload.RootElement.GetProperty("messageTexts")[0].GetString());

        Assert.False((await admin.LoadAsync()).Enabled);
        Assert.Empty((await admin.HistoryAsync()).Messages);
    }

    [CommerceSqlFact]
    public async Task HistoryFiltersBeforePaginationAndFindsAllStatusesByTrackingCode()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Factory.CreateDbContext();
        var order = new Order { CustomerId = "customer", Number = "MG-123", TrackingCode = "TRACK-123" };
        db.Add(order);
        await SalesSmsQueue.CaptureAsync(db, order);
        order.Status = OrderStatus.Shipped;
        await SalesSmsQueue.CaptureAsync(db, order);
        await db.SaveChangesAsync();

        db.AddRange(Enumerable.Range(1, 51).Select(id => new SmsMessage
        {
            EventKey = $"other:{id}", Mobile = "09129999999", Body = "Other order"
        }));
        await db.SaveChangesAsync();

        var admin = fixture.Admin();
        SmsHistoryPage latest = await admin.HistoryAsync();
        Assert.Equal(50, latest.Messages.Count);
        Assert.True(latest.HasNext);
        var next = await admin.HistoryAsync(page: 1);
        Assert.Equal(3, next.Messages.Count);
        Assert.False(next.HasNext);

        foreach (string search in new[] { "MG-123", "TRACK-123", "+۹۸ ۹۱۲ ۱۲۳ ۴۵۶۷" })
        {
            var history = await admin.HistoryAsync(search);
            Assert.Collection(history.Messages,
                message => Assert.EndsWith(":Shipped", message.EventKey),
                message => Assert.EndsWith(":PendingReview", message.EventKey));
            Assert.False(history.HasNext);
        }

        Assert.Empty((await admin.HistoryAsync("TRACK-999")).Messages);
        Assert.Equal(0, fixture.Http.Calls);
    }

    [CommerceSqlFact]
    public async Task DisabledSalesDoNotCaptureAndDisabledWorkerDoesNotSendQueuedMessages()
    {
        await using var fixture = await Fixture.CreateAsync();
        await using var db = fixture.Factory.CreateDbContext();
        var settings = await db.Set<SmsSettings>().SingleAsync();
        settings.SalesEnabled = false; await db.SaveChangesAsync();
        await SalesSmsQueue.CaptureAsync(db, new Order { CustomerId = "customer" });
        await db.SaveChangesAsync();
        Assert.Empty(await db.Set<SmsMessage>().ToListAsync());
        db.Add(new SmsMessage { EventKey = "pending", Mobile = "09121234567", Body = "pending", CreatedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync();
        await fixture.Processor().ProcessAsync(default);
        Assert.Equal(0, fixture.Http.Calls);
        Assert.Equal(SmsState.Queued, (await db.Set<SmsMessage>().AsNoTracking().SingleAsync()).State);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public required CustomerOrderIntegrationTests.Factory Factory { get; init; }
        public SmsSecretStore Secrets { get; } = new(new EphemeralDataProtectionProvider());
        public FakeHttp Http { get; } = new();
        public SmsIrGateway Gateway => new(Http);
        public SmsQueueProcessor Processor() => new(Factory, Secrets, Gateway);
        public SmsSettingsService Admin(bool admin = true) => new(Factory, new CustomerSession(new Auth(admin)), Secrets, Gateway);
        public static async Task<Fixture> CreateAsync()
        {
            var connection = new SqlConnectionStringBuilder(Environment.GetEnvironmentVariable("MERDAS_TEST_SQL")) { InitialCatalog = "MerdasSmsTest_" + Guid.NewGuid().ToString("N") };
            var fixture = new Fixture { Factory = new(new DbContextOptionsBuilder<MerdasGoldDbContext>().UseSqlServer(connection.ConnectionString).Options) };
            await using var db = fixture.Factory.CreateDbContext();
            await db.Database.MigrateAsync();
            var settings = await db.Set<SmsSettings>().SingleAsync();
            Assert.False(settings.Enabled);
            Assert.True(settings.OtpEnabled);
            Assert.True(settings.SalesEnabled);
            Assert.Empty(settings.ProtectedApiKey);
            Assert.Empty(settings.SenderLine);
            settings.Enabled = true; settings.SenderLine = "30001234"; settings.ProtectedApiKey = fixture.Secrets.Protect("test-secret");
            db.Users.Add(new ApplicationUser { Id = "customer", UserName = "customer", PhoneNumber = "09121234567", PhoneNumberConfirmed = true });
            await db.SaveChangesAsync();
            return fixture;
        }
        public async ValueTask DisposeAsync()
        {
            await using var db = Factory.CreateDbContext();
            if (!db.Database.GetDbConnection().Database.StartsWith("MerdasSmsTest_")) throw new InvalidOperationException();
            await db.Database.EnsureDeletedAsync();
        }
    }
    private sealed class Auth(bool admin) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() => Task.FromResult(new AuthenticationState(
            new ClaimsPrincipal(new ClaimsIdentity(admin ? [new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Administrator")]
                : [new Claim(CustomerEndpoints.CustomerClaim, "customer")], "test"))));
    }
    private sealed class FakeHttp : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls;
        public string Body = "", Key = "";
        public string Response = "{\"status\":1,\"data\":{\"messageIds\":[123]}}";
        public Exception? Error;
        public HttpClient CreateClient(string name) => new(this, false) { BaseAddress = new Uri("https://api.sms.ir/v1/") };
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            if (Error is not null) throw Error;
            Key = request.Headers.GetValues("x-api-key").Single();
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new(HttpStatusCode.OK) { Content = new StringContent(Response) };
        }
    }
}
