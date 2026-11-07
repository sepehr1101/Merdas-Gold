using System.Net.Http.Headers;
using System.Text.Json;

namespace MerdasGold.Features.Pricing.Services;

public sealed class EitaaRateClient(IHttpClientFactory clients, ILogger<EitaaRateClient> logger)
{
    public async Task<bool> SendAsync(string token, string channel, byte[] image, string caption, CancellationToken ct)
    {
        try
        {
            using var client = clients.CreateClient("eitaa-rates");
            using var form = new MultipartFormDataContent();
            using var file = new ByteArrayContent(image);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "file", "market-rates.png");
            form.Add(new StringContent(channel), "chat_id");
            form.Add(new StringContent(caption), "caption");
            using var response = await client.PostAsync($"{Uri.EscapeDataString(token)}/sendFile", form, ct);
            if (response.IsSuccessStatusCode)
            {
                using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (result.RootElement.ValueKind == JsonValueKind.Object
                    && result.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                    return true;
            }
            logger.LogWarning("Eitaa did not confirm delivery (HTTP {StatusCode})", (int)response.StatusCode);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The request URL contains the token; never log exception messages or request URLs.
            logger.LogWarning("Eitaa delivery could not be confirmed ({ErrorType})", ex.GetType().Name);
        }
        return false;
    }
}
