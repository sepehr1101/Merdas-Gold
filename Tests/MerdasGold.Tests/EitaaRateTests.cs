using System.Net;
using MerdasGold.Features.Pricing.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MerdasGold.Tests;

public sealed class EitaaRateTests
{
    [Fact]
    public void ScheduleOnlySendsEnabledSlotsWithinTheDeliveryWindow()
    {
        // 09:30 Tehran is 06:00 UTC.
        var slot = new DateTime(2026, 11, 7, 6, 0, 0, DateTimeKind.Utc);
        Assert.True(EitaaDeliverySchedule.IsDue(true, "09:30", slot, slot));
        Assert.True(EitaaDeliverySchedule.IsDue(true, "۰۹:۳۰", slot, slot.AddMinutes(9)));
        Assert.False(EitaaDeliverySchedule.IsDue(false, "09:30", slot, slot));
        Assert.False(EitaaDeliverySchedule.IsDue(true, "10:30", slot, slot));
        Assert.False(EitaaDeliverySchedule.IsDue(true, "invalid", slot, slot));
        Assert.False(EitaaDeliverySchedule.IsDue(true, "09:30", slot, slot.AddSeconds(-1)));
        Assert.False(EitaaDeliverySchedule.IsDue(true, "09:30", slot, slot.AddMinutes(10)));
    }

    [Theory]
    [InlineData("https://eitaa.com/merdasgold/", "merdasgold")]
    [InlineData("eitaa.com/merdasgold", "merdasgold")]
    [InlineData(" @merdas_gold ", "merdas_gold")]
    [InlineData("1404", "1404")]
    public void ChannelAcceptsPublicAddressUsernameAndNumericId(string input, string expected)
    {
        Assert.True(EitaaChannelAddress.TryNormalize(input, out var channel));
        Assert.Equal(expected, channel);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("https://example.com/channel")]
    [InlineData("https://eitaa.com/channel/123")]
    [InlineData("https://eitaa.com/joinchat/secret")]
    [InlineData("https://eitaa.com/channel?x=1")]
    [InlineData("https://eitaa.com@evil.com/channel")]
    public void ChannelRejectsInvalidAddresses(string? input) =>
        Assert.False(EitaaChannelAddress.TryNormalize(input, out _));

    [Theory]
    [InlineData(200, "{\"ok\":true}", true)]
    [InlineData(200, "{\"ok\":false}", false)]
    [InlineData(200, "{\"ok\":\"true\"}", false)]
    [InlineData(200, "[]", false)]
    [InlineData(200, "invalid-json", false)]
    [InlineData(403, "{\"ok\":true}", false)]
    public async Task UploadUsesEitaayarProtocolAndRequiresConfirmedSuccess(int status, string body, bool expected)
    {
        var handler = new Handler(status, body);
        var client = new EitaaRateClient(handler, NullLogger<EitaaRateClient>.Instance);
        Assert.Equal(expected, await client.SendAsync("test:token", "my_channel", [1, 2, 3], "rates", default));
        Assert.Equal(1, handler.Calls);
        Assert.True(handler.Validated);
    }

    private sealed class Handler(int status, string body) : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls { get; private set; }
        public bool Validated { get; private set; }
        public HttpClient CreateClient(string name)
        {
            Assert.Equal("eitaa-rates", name);
            return new(this, false) { BaseAddress = new Uri("https://eitaayar.ir/api/") };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://eitaayar.ir/api/test%3Atoken/sendFile", request.RequestUri!.AbsoluteUri);
            var form = Assert.IsType<MultipartFormDataContent>(request.Content);
            var parts = form.ToDictionary(x => x.Headers.ContentDisposition!.Name!.Trim('"'));
            Assert.Equal("my_channel", await parts["chat_id"].ReadAsStringAsync(ct));
            Assert.Equal("rates", await parts["caption"].ReadAsStringAsync(ct));
            Assert.Equal("image/png", parts["file"].Headers.ContentType!.MediaType);
            Assert.Equal(new byte[] { 1, 2, 3 }, await parts["file"].ReadAsByteArrayAsync(ct));
            Assert.False(parts.ContainsKey("photo"));
            Validated = true;
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        }
    }
}
