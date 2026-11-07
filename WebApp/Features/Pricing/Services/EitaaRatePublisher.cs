using MerdasGold.Features.OperationLogs.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.StoreInformation.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace MerdasGold.Features.Pricing.Services;

public sealed class EitaaRatePublisher(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    IDbContextFactory<MerdasGoldDbContext> factory,
    IDataProtectionProvider protection,
    GoldRateService rates,
    EitaaRateClient client,
    ILogger<EitaaRatePublisher> logger)
{

    public async Task<string> PublishAsync(DateTime? slotUtc, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var settings = await db.StoreSocialNetworks.Where(x => x.Key == "eitaa")
            .Select(x => new { Channel = x.EitaaChannel ?? x.Username, x.ProtectedEitaaToken,
                x.EitaaEnabled, x.EitaaSendTimes, x.RowVersion }).SingleOrDefaultAsync(ct);
        if (slotUtc is { } scheduledSlot && (settings is null
            || !EitaaDeliverySchedule.IsDue(settings.EitaaEnabled, settings.EitaaSendTimes, scheduledSlot, DateTime.UtcNow)))
            return "eitaa-skipped";
        var channel = settings?.Channel;
        if (string.IsNullOrEmpty(channel) || channel.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_'))
            return "eitaa-channel";

        var token = configuration["Eitaa:BotToken"]?.Trim();
        if (settings?.ProtectedEitaaToken is { } protectedToken)
        {
            try { token = protection.CreateProtector(StoreInformationService.EitaaTokenPurpose).Unprotect(protectedToken); }
            catch (CryptographicException) { return "eitaa-token-unreadable"; }
        }
        if (string.IsNullOrEmpty(token)) return "eitaa-token";

        // Reserve the slot durably before calling Eitaa. A timeout can occur after Eitaa has accepted the post.
        var attemptKey = slotUtc is { } slot ? $"eitaa-rates:{slot:yyyyMMddHHmm}" : null;
        if (attemptKey is not null && await db.OpLogs.AnyAsync(x => x.UserId == attemptKey, ct))
            return "eitaa-claimed";

        var market = await rates.CurrentMarketRatesAsync(ct);
        if (market is null || !BaleRateImage.HasRequiredRates(market)) return "eitaa-rates";

        byte[] photo;
        try
        {
            photo = await BaleRateImage.RenderAsync(market, environment.WebRootPath, configuration["Eitaa:BrowserPath"] ?? configuration["Bale:BrowserPath"], ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Unable to render Eitaa market rates");
            return "eitaa-image";
        }

        // Rendering can take seconds. Discard the image if the schedule or destination changed meanwhile.
        if (slotUtc is { } readySlot)
        {
            var current = await db.StoreSocialNetworks.Where(x => x.Key == "eitaa")
                .Select(x => new { x.EitaaEnabled, x.EitaaSendTimes, x.RowVersion }).SingleOrDefaultAsync(ct);
            if (current is null || !current.RowVersion.AsSpan().SequenceEqual(settings!.RowVersion)
                || !EitaaDeliverySchedule.IsDue(current.EitaaEnabled, current.EitaaSendTimes, readySlot, DateTime.UtcNow))
                return "eitaa-skipped";
        }

        var description = $"ارسال تصویر نرخ‌ها به کانال {channel} در ایتا";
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
            if (claimed == 0) return "eitaa-claimed";
        }

        var sent = await client.SendAsync(token, channel, photo,
            slotUtc.HasValue ? "نرخ روزانه طلا و ارز | مرداس گلد" : "ارسال آزمایشی نرخ‌ها | مرداس گلد", ct);
        var status = sent ? "eitaa-sent" : "eitaa-send";

        description += status == "eitaa-sent" ? "؛ موفق." : "؛ ایتا دریافت تصویر را تأیید نکرد.";
        if (attemptKey is not null)
        {
            await db.OpLogs.Where(x => x.UserId == attemptKey)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Description, description), ct);
        }
        else
        {
            db.OpLogs.Add(new OpLog
            {
                UserId = "eitaa-rates:test", UserName = "سامانه",
                OperationDateTime = now, Description = "آزمایش " + description
            });
            await db.SaveChangesAsync(ct);
        }
        return status;
    }
}

public sealed class EitaaRateWorker(
    EitaaRatePublisher publisher,
    IDbContextFactory<MerdasGoldDbContext> factory,
    ILogger<EitaaRateWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var completedSlots = new HashSet<DateTime>();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await using var db = await factory.CreateDbContextAsync(stoppingToken);
                var configured = await db.StoreSocialNetworks.Where(x => x.Key == "eitaa")
                    .Select(x => new { x.EitaaEnabled, x.EitaaSendTimes }).SingleOrDefaultAsync(stoppingToken);
                if (configured?.EitaaEnabled != true) continue;
                if (!BaleSendSchedule.TryParse(configured.EitaaSendTimes ?? BaleSendSchedule.DefaultTimes, out var times))
                {
                    logger.LogWarning("Stored Eitaa delivery schedule is invalid");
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
                    if (result is "eitaa-sent" or "eitaa-claimed" or "eitaa-send")
                        completedSlots.Add(slot);
                    else if (result != "eitaa-skipped")
                        logger.LogWarning("Scheduled Eitaa image is not ready ({Reason})", result);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled Eitaa market image failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
