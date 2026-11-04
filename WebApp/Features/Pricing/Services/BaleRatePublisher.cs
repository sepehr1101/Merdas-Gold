using System.Net.Http.Headers;
using System.Text.Json;
using MerdasGold.Features.OperationLogs.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.StoreInformation.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace MerdasGold.Features.Pricing.Services;

public sealed class BaleRatePublisher(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    IDbContextFactory<MerdasGoldDbContext> factory,
    IDataProtectionProvider protection,
    GoldRateService rates,
    IHttpClientFactory clients,
    ILogger<BaleRatePublisher> logger)
{
    internal bool Scheduled => configuration.GetValue<bool>("Bale:Enabled");

    public async Task<string> PublishAsync(DateTime? slotUtc, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var settings = await db.StoreSocialNetworks.Where(x => x.Key == "bale")
            .Select(x => new { Channel = x.BaleChannel ?? x.Username, x.ProtectedBaleToken }).SingleOrDefaultAsync(ct);
        var channel = settings?.Channel;
        if (string.IsNullOrEmpty(channel) || channel.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            return "bale-channel";

        var token = configuration["Bale:BotToken"]?.Trim();
        if (settings?.ProtectedBaleToken is { } protectedToken)
        {
            try { token = protection.CreateProtector(StoreInformationService.BaleTokenPurpose).Unprotect(protectedToken); }
            catch (CryptographicException) { return "bale-token-unreadable"; }
        }
        if (string.IsNullOrEmpty(token)) return "bale-token";

        // Reserve the slot durably before calling Bale. A timeout can occur after Bale has accepted the post.
        var attemptKey = slotUtc is { } slot ? $"bale-rates:{slot:yyyyMMddHHmm}" : null;
        if (attemptKey is not null && await db.OpLogs.AnyAsync(x => x.UserId == attemptKey, ct))
            return "bale-claimed";

        var market = await rates.CurrentMarketRatesAsync(ct);
        if (market is null || !BaleRateImage.HasRequiredRates(market)) return "bale-rates";

        byte[] photo;
        try
        {
            photo = await BaleRateImage.RenderAsync(market, environment.WebRootPath, configuration["Bale:BrowserPath"], ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Unable to render Bale market rates");
            return "bale-image";
        }

        var description = $"ارسال تصویر نرخ‌ها به کانال @{channel} در بله";
        var now = DateTime.UtcNow;
        if (attemptKey is not null)
        {
            var pending = description + "؛ نتیجه ارسال ثبت نشده است.";
            var claimed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO [OpLog] ([UserId], [UserName], [Description], [OperationDateTime], [IpAddress])
                SELECT {attemptKey}, N'سامانه', {pending}, {now}, N''
                WHERE NOT EXISTS (
                    SELECT 1 FROM [OpLog] WITH (UPDLOCK, HOLDLOCK) WHERE [UserId] = {attemptKey}
                );
                """, ct);
            if (claimed == 0) return "bale-claimed";
        }

        var status = "bale-send";
        try
        {
            using var client = clients.CreateClient("bale-rates");
            using var form = new MultipartFormDataContent();
            using var file = new ByteArrayContent(photo);
            file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(file, "photo", "market-rates.png");
            form.Add(new StringContent("@" + channel), "chat_id");
            form.Add(new StringContent(slotUtc.HasValue ? "نرخ طلا، دلار و سکه | مرداس گلد" : "ارسال آزمایشی نرخ‌ها | مرداس گلد"), "caption");
            using var response = await client.PostAsync($"bot{Uri.EscapeDataString(token)}/sendPhoto", form, ct);
            if (response.IsSuccessStatusCode)
            {
                using var result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                if (result.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                    status = "bale-sent";
            }
            if (status != "bale-sent")
                logger.LogWarning("Bale did not confirm delivery (HTTP {StatusCode})", (int)response.StatusCode);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // The request URL contains the bot token. Log only the exception type.
            logger.LogWarning("Bale delivery could not be confirmed ({ErrorType})", ex.GetType().Name);
        }

        description += status == "bale-sent" ? "؛ موفق." : "؛ بله دریافت تصویر را تأیید نکرد.";
        if (attemptKey is not null)
        {
            await db.OpLogs.Where(x => x.UserId == attemptKey)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Description, description), ct);
        }
        else
        {
            db.OpLogs.Add(new OpLog
            {
                UserId = "bale-rates:test", UserName = "سامانه",
                OperationDateTime = now, Description = "آزمایش " + description
            });
            await db.SaveChangesAsync(ct);
        }
        return status;
    }
}

public sealed class BaleRateWorker(
    BaleRatePublisher publisher,
    IDbContextFactory<MerdasGoldDbContext> factory,
    ILogger<BaleRateWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var completedSlots = new HashSet<DateTime>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            if (!publisher.Scheduled) continue;
            try
            {
                await using var db = await factory.CreateDbContextAsync(stoppingToken);
                var configured = await db.StoreSocialNetworks.Where(x => x.Key == "bale")
                    .Select(x => x.BaleSendTimes).SingleOrDefaultAsync(stoppingToken);
                if (!BaleSendSchedule.TryParse(configured ?? BaleSendSchedule.DefaultTimes, out var times))
                {
                    logger.LogWarning("Stored Bale delivery schedule is invalid");
                    continue;
                }

                var now = DateTime.UtcNow;
                var cutoff = now - BaleSendSchedule.DeliveryWindow;
                completedSlots.RemoveWhere(slot => slot <= cutoff);
                foreach (var slot in BaleSendSchedule.DueSlots(times, now).Order())
                {
                    if (completedSlots.Contains(slot) || DateTime.UtcNow - slot >= BaleSendSchedule.DeliveryWindow)
                        continue;

                    var result = await publisher.PublishAsync(slot, stoppingToken);
                    if (result is "bale-sent" or "bale-claimed" or "bale-send")
                        completedSlots.Add(slot);
                    else
                        logger.LogWarning("Scheduled Bale image is not ready ({Reason})", result);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled Bale market image failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
