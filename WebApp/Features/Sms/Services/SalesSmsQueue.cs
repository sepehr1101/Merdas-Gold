using System.Globalization;
using MerdasGold.Features.Customers.Services;
using MerdasGold.Features.Orders.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Sms.Entities;
using Microsoft.EntityFrameworkCore;

namespace MerdasGold.Features.Sms.Services;

public static class SalesSmsQueue
{
    // Enqueue inside the order transaction: rolled-back orders cannot send SMS.
    public static async Task CaptureAsync(MerdasGoldDbContext db, Order order, CancellationToken ct = default)
    {
        var settings = await db.Set<SmsSettings>().AsNoTracking().SingleAsync(ct);
        if (!settings.Enabled || !settings.SalesEnabled) return;
        var mobile = await db.Users.Where(x => x.Id == order.CustomerId && x.PhoneNumberConfirmed)
            .Select(x => x.PhoneNumber).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(mobile)) return;
        try { mobile = CustomerOtpService.NormalizeMobile(mobile); }
        catch (ArgumentException) { return; }
        db.Add(new SmsMessage
        {
            EventKey = $"order:{order.Id:N}:{order.Status}", Mobile = mobile, Body = Render(order),
            CreatedUtc = DateTime.UtcNow, State = SmsState.Queued
        });
    }

    public static string Render(Order order)
    {
        var status = order.Status switch
        {
            OrderStatus.PendingReview => "ثبت شد و در انتظار بررسی است",
            OrderStatus.Confirmed => "تأیید شد",
            OrderStatus.Preparing => "در حال آماده‌سازی است",
            OrderStatus.Shipped => order.Delivery == DeliveryMethod.Pickup ? "آماده تحویل حضوری است" : "ارسال شد",
            OrderStatus.Delivered => "تحویل شد",
            OrderStatus.Cancelled => "لغو شد",
            OrderStatus.Expired => "به دلیل پایان مهلت رزرو، منقضی شد",
            _ => throw new ArgumentOutOfRangeException(nameof(order))
        };
        var text = $"مرداس گلد\nسفارش {order.Number} {status}.";
        if (order.Status == OrderStatus.PendingReview) text += $"\nمبلغ: {order.Total.ToString("N0", CultureInfo.GetCultureInfo("fa-IR"))} تومان";
        if (order.Status == OrderStatus.Shipped && order.Delivery != DeliveryMethod.Pickup && !string.IsNullOrWhiteSpace(order.TrackingCode))
            text += $"\nکد رهگیری: {order.TrackingCode}";
        return text;
    }
}

public sealed class SmsQueueProcessor(IDbContextFactory<MerdasGoldDbContext> factory, SmsSecretStore secrets, SmsIrGateway gateway)
{
    public async Task ProcessAsync(CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        // A crashed process may have sent its request. Do not resend those messages.
        var stale = DateTime.UtcNow.AddMinutes(-5);
        await db.Set<SmsMessage>().Where(x => x.State == SmsState.Processing && x.AttemptedUtc < stale)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SmsState.Uncertain)
                .SetProperty(x => x.Result, "پردازش قطع شد؛ پیش از ارسال مجدد، پنل sms.ir را بررسی کنید."), ct);
        for (var i = 0; i < 20 && !ct.IsCancellationRequested; i++)
        {
            var settings = await db.Set<SmsSettings>().AsNoTracking().SingleAsync(ct);
            if (!settings.Enabled || !settings.SalesEnabled) return;
            var item = await db.Set<SmsMessage>().AsNoTracking().Where(x => x.State == SmsState.Queued).OrderBy(x => x.Id).FirstOrDefaultAsync(ct);
            if (item is null) return;
            // Claim atomically across processes before making the HTTP request.
            var claimed = await db.Set<SmsMessage>().Where(x => x.Id == item.Id && x.State == SmsState.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, SmsState.Processing)
                    .SetProperty(x => x.AttemptedUtc, DateTime.UtcNow).SetProperty(x => x.SenderLine, settings.SenderLine), ct);
            if (claimed == 0) continue;
            SmsGatewayResult result;
            try
            {
                result = await gateway.SendAsync(secrets.Unprotect(settings.ProtectedApiKey), settings.SenderLine, new(item.Mobile, item.Body), ct);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                result = new(false, false, "تنظیمات پیامک معتبر نیست؛ کلید API و سرشماره را بررسی کنید.");
            }
            var state = result.Accepted ? SmsState.Accepted : result.Uncertain ? SmsState.Uncertain : SmsState.Rejected;
            // A shutdown during this update leaves Processing, recovered as Uncertain next run.
            await db.Set<SmsMessage>().Where(x => x.Id == item.Id && x.State == SmsState.Processing)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.State, state).SetProperty(x => x.Result, result.Note)
                    .SetProperty(x => x.ProviderMessageId, result.MessageId), ct);
        }
    }
}

public sealed class SmsWorker(IServiceScopeFactory scopes, ILogger<SmsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<SmsQueueProcessor>().ProcessAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogError(error, "Could not process sales SMS queue"); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
