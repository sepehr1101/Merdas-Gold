using System.Net;
using System.Text;
using System.Text.Json;
using MerdasGold.Features.Orders.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Sms.Entities;
using MerdasGold.Features.Sms.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MerdasGold.Tests;

public sealed class SmsProtocolTests
{
    [Theory]
    [InlineData("  MG-۱۲۳  ")]
    [InlineData("TRACK-123")]
    [InlineData("٠٩١٢١٢٣٤٥٦٧")]
    [InlineData("+۹۸ (۹۱۲) ۱۲۳-۴۵۶۷")]
    [InlineData("00989121234567")]
    public void HistorySearchFindsTheWholeOrderUsingStoredEventKeys(string search)
    {
        var order = new Order { Number = "MG-123", TrackingCode = "TRACK-123" };
        SmsMessage[] messages =
        [
            new() { Id = 1, EventKey = $"order:{order.Id:N}:PendingReview", Mobile = "09121234567" },
            new() { Id = 2, EventKey = $"order:{order.Id:N}:Shipped", Mobile = "09121234567" },
            new() { Id = 3, EventKey = $"order:{Guid.NewGuid():N}:Shipped", Mobile = "09129999999", Body = "TRACK-123" }
        ];
        var results = SmsSettingsService.SearchHistory(messages.AsQueryable(), new[] { order }.AsQueryable(), search);
        Assert.Equal(new long[] { 1, 2 }, results.Select(message => message.Id));
    }

    [Fact]
    public void HistorySearchTranslatesTheOrderLookupAndPaginationToSqlServer()
    {
        var options = new DbContextOptionsBuilder<MerdasGoldDbContext>()
            .UseSqlServer("Server=localhost;Database=MerdasGoldTest;Integrated Security=true")
            .Options;
        using var db = new MerdasGoldDbContext(options);
        var query = SmsSettingsService.SearchHistory(db.Set<SmsMessage>(), db.Set<Order>(), "TRACK-123")
            .OrderByDescending(message => message.Id).Skip(50).Take(51);
        string sql = query.ToQueryString();
        Assert.Contains("[CustomerOrders]", sql);
        Assert.Contains("[EventKey]", sql);
        Assert.Contains("OFFSET", sql);
    }

    [Fact]
    public async Task SendsPerRecipientTextAndConfiguredLineWithHeaderAuthentication()
    {
        var handler = new Handler("{\"status\":1,\"data\":{\"messageIds\":[12345]}}");
        var gateway = new SmsIrGateway(new Clients(handler));
        var result = await gateway.SendAsync("test-secret", "30001234", new("+989121234567", "کد ورود: 123456"));
        Assert.True(result.Accepted);
        Assert.False(result.Uncertain);
        Assert.Equal(12345L, result.MessageId);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("https://api.sms.ir/v1/send/likeToLike", handler.Url);
        Assert.Equal("test-secret", handler.Key);
        using var json = JsonDocument.Parse(handler.Body!);
        Assert.Equal(30001234L, json.RootElement.GetProperty("lineNumber").GetInt64());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("sendDateTime").ValueKind);
        Assert.Equal("09121234567", json.RootElement.GetProperty("mobiles")[0].GetString());
        Assert.Equal("کد ورود: 123456", json.RootElement.GetProperty("messageTexts")[0].GetString());
    }

    [Theory]
    [InlineData(200, "{\"status\":1,\"data\":{\"messageIds\":[]}}", true)]
    [InlineData(200, "{\"status\":1,\"data\":{\"messageIds\":[0]}}", true)]
    [InlineData(200, "{\"status\":1,\"data\":{\"messageIds\":[1,2]}}", true)]
    [InlineData(200, "{\"status\":1,\"data\":{\"messageIds\":[\"bad\"]}}", true)]
    [InlineData(200, "{}", true)]
    [InlineData(200, "not-json", true)]
    [InlineData(200, "{\"status\":101,\"message\":\"secret echoed\"}", false)]
    [InlineData(401, "secret echoed", false)]
    [InlineData(429, "", false)]
    [InlineData(500, "", true)]
    [InlineData(408, "", true)]
    public async Task DistinguishesRejectionFromUncertainResultWithoutExposingResponses(int status, string body, bool uncertain)
    {
        var handler = new Handler(body, (HttpStatusCode)status);
        var result = await new SmsIrGateway(new Clients(handler)).SendAsync("test-secret", "30001234", new("09121234567", "message"));
        Assert.False(result.Accepted);
        Assert.Equal(uncertain, result.Uncertain);
        Assert.Null(result.MessageId);
        Assert.DoesNotContain("secret", result.Note);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NetworkFailureAndTimeoutAreUncertainAndNeverRetried(bool timeout)
    {
        var handler = new Handler("") { Error = timeout ? new TaskCanceledException() : new HttpRequestException() };
        var result = await new SmsIrGateway(new Clients(handler)).SendAsync("test-secret", "30001234", new("09121234567", "message"));
        Assert.True(result.Uncertain);
        Assert.False(result.Accepted);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("", "message")]
    [InlineData("invalid", "message")]
    [InlineData("30001234", "")]
    public async Task InvalidMessageIsRejectedBeforeMakingNetworkCalls(string line, string message)
    {
        var handler = new Handler("");
        await Assert.ThrowsAsync<ArgumentException>(() => new SmsIrGateway(new Clients(handler)).SendAsync("test-secret", line, new("09121234567", message)));
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ConnectionCheckUsesReadOnlyCreditEndpoint()
    {
        var handler = new Handler("{\"status\":1,\"data\":100}");
        Assert.True(await new SmsIrGateway(new Clients(handler)).CheckConnectionAsync("test-secret"));
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal("https://api.sms.ir/v1/credit", handler.Url);
        Assert.Null(handler.Body);
    }

    [Fact]
    public void CredentialsAreProtectedAndUnreadableCiphertextFailsWithSafeMessage()
    {
        var store = new SmsSecretStore(new EphemeralDataProtectionProvider());
        var encrypted = store.Protect("test-secret");
        Assert.DoesNotContain("test-secret", encrypted);
        Assert.Equal("test-secret", store.Unprotect(encrypted));
        Assert.Throws<ArgumentException>(() => store.Protect("key\r\nheader"));
        Assert.Throws<InvalidOperationException>(() => store.Unprotect("broken"));
    }

    [Theory]
    [InlineData(OrderStatus.PendingReview)]
    [InlineData(OrderStatus.Confirmed)]
    [InlineData(OrderStatus.Preparing)]
    [InlineData(OrderStatus.Shipped)]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Expired)]
    public void EverySalesEventHasACustomerMessage(OrderStatus status)
    {
        var body = SalesSmsQueue.Render(new Order { Number = "MG-123", Status = status, Total = 12_000, TrackingCode = "TRACK-123", Delivery = DeliveryMethod.CoordinatedDelivery });
        Assert.Contains("MG-123", body);
        Assert.Contains("مرداس", body);
        if (status == OrderStatus.Shipped) Assert.Contains("TRACK-123", body);
        else Assert.DoesNotContain("TRACK-123", body);
        Assert.InRange(body.Length, 1, 2000);
    }

    [Fact]
    public void PickupMessageDoesNotClaimAPackageWasShipped()
    {
        var body = SalesSmsQueue.Render(new Order { Number = "MG-123", Status = OrderStatus.Shipped, Delivery = DeliveryMethod.Pickup, TrackingCode = "hidden" });
        Assert.Contains("آماده تحویل حضوری", body);
        Assert.DoesNotContain("hidden", body);
    }

    private sealed class Clients(Handler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new Uri("https://api.sms.ir/v1/") };
    }
    private sealed class Handler(string response, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Url, Key, Body;
        public HttpMethod? Method;
        public int Calls;
        public Exception? Error;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            if (Error is not null) throw Error;
            Url = request.RequestUri!.ToString(); Method = request.Method;
            Key = request.Headers.GetValues("x-api-key").Single();
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new(status) { Content = new StringContent(response, Encoding.UTF8, "application/json") };
        }
    }
}
