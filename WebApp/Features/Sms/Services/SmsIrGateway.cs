using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using MerdasGold.Features.Customers.Services;

namespace MerdasGold.Features.Sms.Services;

public sealed record SmsGatewayResult(bool Accepted, bool Uncertain, string Note, long? MessageId = null);
public sealed record SmsRecipientMessage(string Recipient, string Message);

public sealed class SmsIrGateway(IHttpClientFactory clients)
{
    public async Task<SmsGatewayResult> SendAsync(string apiKey, string senderLine, SmsRecipientMessage item, CancellationToken ct = default)
    {
        var mobile = CustomerOtpService.NormalizeMobile(item.Recipient);
        if (!long.TryParse(senderLine, out var line) || line <= 0 || senderLine.Any(c => c is < '0' or > '9'))
            throw new ArgumentException("سرشماره پیامک معتبر نیست.");
        if (string.IsNullOrWhiteSpace(item.Message) || item.Message.Length > 2000)
            throw new ArgumentException("متن پیامک باید بین ۱ تا ۲۰۰۰ نویسه باشد.");
        using var request = new HttpRequestMessage(HttpMethod.Post, "send/likeToLike");
        request.Headers.Add("x-api-key", apiKey);
        request.Content = JsonContent.Create(new
        {
            lineNumber = line,
            messageTexts = new[] { item.Message },
            mobiles = new[] { mobile },
            sendDateTime = (int?)null
        });
        try
        {
            using var client = clients.CreateClient("sms-ir");
            using var response = await client.SendAsync(request, ct);
            if ((int)response.StatusCode >= 500 || response.StatusCode == HttpStatusCode.RequestTimeout)
                return new(false, true, "نتیجه ارسال نامشخص است؛ پیش از ارسال مجدد، پنل sms.ir را بررسی کنید.");
            if (!response.IsSuccessStatusCode)
                return new(false, false, $"درخواست پیامک رد شد (HTTP {(int)response.StatusCode}).");
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = json.RootElement;
            if (!root.TryGetProperty("status", out var status) || !status.TryGetInt32(out var code))
                return new(false, true, "پاسخ نامعتبر سرویس؛ نتیجه ارسال نامشخص است.");
            if (code != 1) return new(false, false, $"سرویس پیامک درخواست را با کد {code} رد کرد.");
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
                || !data.TryGetProperty("messageIds", out var ids) || ids.ValueKind != JsonValueKind.Array
                || ids.GetArrayLength() != 1 || !ids[0].TryGetInt64(out var id) || id <= 0)
                return new(false, true, "شناسه پیامک دریافت نشد؛ نتیجه ارسال نامشخص است.");
            return new(true, false, "پذیرفته‌شده در sms.ir؛ تحویل به گوشی هنوز تأیید نشده است.", id);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException or FormatException)
        {
            // Never retry an ambiguous request: the provider may already have sent it.
            return new(false, true, "ارتباط یا پاسخ سرویس نامعتبر بود؛ نتیجه ارسال نامشخص است.");
        }
    }

    public async Task<bool> CheckConnectionAsync(string apiKey, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "credit");
        request.Headers.Add("x-api-key", apiKey);
        try
        {
            using var client = clients.CreateClient("sms-ir");
            using var response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return false;
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return json.RootElement.TryGetProperty("status", out var status) && status.TryGetInt32(out var code) && code == 1;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException) { return false; }
    }
}
