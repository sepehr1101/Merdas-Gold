using System.Security.Cryptography;
using MerdasGold.Features.Customers.Services;
using MerdasGold.Features.OperationLogs.Entities;
using MerdasGold.Features.Orders.Entities;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Sms.Entities;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MerdasGold.Features.Sms.Services;

public sealed class SmsSecretStore(IDataProtectionProvider protection)
{
    private readonly IDataProtector protector = protection.CreateProtector("MerdasGold.Sms.ApiKey.v1");
    public string Protect(string key)
    {
        key = key.Trim();
        if (key.Length is < 8 or > 256 || key.Any(char.IsWhiteSpace) || key.Any(char.IsControl))
            throw new ArgumentException("کلید API معتبر نیست؛ از کلید بخش برنامه‌نویسان sms.ir استفاده کنید.");
        return protector.Protect(key);
    }
    public string Unprotect(string key)
    {
        try { return protector.Unprotect(key); }
        catch (CryptographicException) { throw new InvalidOperationException("کلید API قابل بازیابی نیست؛ آن را دوباره در تنظیمات ثبت کنید."); }
    }
}

public sealed record SmsHistoryPage(IReadOnlyList<SmsMessage> Messages, bool HasNext);

public sealed class SmsSettingsService(IDbContextFactory<MerdasGoldDbContext> factory, CustomerSession session,
    SmsSecretStore secrets, SmsIrGateway gateway)
{
    public async Task<SmsSettings> LoadAsync()
    {
        await session.RequireAdminAsync();
        await using var db = await factory.CreateDbContextAsync();
        var settings = await db.Set<SmsSettings>().AsNoTracking().SingleAsync();
        // Return presence only; never bind ciphertext or plaintext to the browser.
        settings.ProtectedApiKey = settings.ProtectedApiKey.Length > 0 ? "configured" : "";
        return settings;
    }

    public async Task SaveAsync(SmsSettings input, string? newKey)
    {
        var actor = await session.RequireAdminAsync();
        var line = CustomerOtpService.NormalizeDigits(input.SenderLine);
        if (line.Length > 20 || (line.Length > 0 && (!long.TryParse(line, out var number) || number <= 0 || line.Any(c => c is < '0' or > '9'))))
            throw new ArgumentException("سرشماره باید یک عدد معتبر باشد.");
        await using var db = await factory.CreateDbContextAsync();
        var row = await db.Set<SmsSettings>().SingleAsync();
        // EF only checks the row version on updates. Reject stale forms even when the submitted values are unchanged.
        if (!row.RowVersion.AsSpan().SequenceEqual(input.RowVersion))
            throw new DbUpdateConcurrencyException();

        db.Entry(row).Property(x => x.RowVersion).OriginalValue = input.RowVersion;
        if (!string.IsNullOrWhiteSpace(newKey)) row.ProtectedApiKey = secrets.Protect(newKey);
        if (input.Enabled && (row.ProtectedApiKey.Length == 0 || line.Length == 0))
            throw new ArgumentException("برای فعال‌سازی پیامک، کلید API و سرشماره را ثبت کنید.");
        row.Enabled = input.Enabled; row.OtpEnabled = input.OtpEnabled; row.SalesEnabled = input.SalesEnabled; row.SenderLine = line;
        db.Add(new OpLog { UserId = actor, UserName = actor, OperationDateTime = DateTime.UtcNow, IpAddress = "پنل مدیریت",
            Description = $"تنظیم پیامک sms.ir: فعال={row.Enabled}، OTP={row.OtpEnabled}، فروش={row.SalesEnabled}، سرشماره={line}، تغییر کلید={!string.IsNullOrWhiteSpace(newKey)}" });
        await db.SaveChangesAsync();
    }

    public async Task<bool> CheckConnectionAsync()
    {
        await session.RequireAdminAsync();
        await using var db = await factory.CreateDbContextAsync();
        var key = await db.Set<SmsSettings>().Select(x => x.ProtectedApiKey).SingleAsync();
        if (key.Length == 0) throw new ArgumentException("ابتدا کلید API را ذخیره کنید.");
        return await gateway.CheckConnectionAsync(secrets.Unprotect(key));
    }

    public async Task<SmsGatewayResult> SendTestAsync(string mobile)
    {
        await session.RequireAdminAsync();
        await using var db = await factory.CreateDbContextAsync();
        SmsSettings settings = await db.Set<SmsSettings>().AsNoTracking().SingleAsync();
        if (settings.ProtectedApiKey.Length == 0 || settings.SenderLine.Length == 0)
            throw new ArgumentException("ابتدا کلید API و سرشماره را ذخیره کنید.");

        return await gateway.SendAsync(secrets.Unprotect(settings.ProtectedApiKey), settings.SenderLine,
            new(mobile, "مرداس گلد\nاین پیامک برای آزمایش ارسال از پنل مدیریت است."));
    }

    private const int HistoryPageSize = 50;

    public async Task<SmsHistoryPage> HistoryAsync(string? search = null, int page = 0)
    {
        await session.RequireAdminAsync();
        await using var db = await factory.CreateDbContextAsync();
        List<SmsMessage> messages = await SearchHistory(db.Set<SmsMessage>().AsNoTracking(), db.Set<Order>(), search)
            .OrderByDescending(x => x.Id)
            .Skip(page * HistoryPageSize)
            .Take(HistoryPageSize + 1)
            .ToListAsync();
        bool hasNext = messages.Count > HistoryPageSize;
        if (hasNext)
            messages.RemoveAt(HistoryPageSize);
        return new(messages, hasNext);
    }

    internal static IQueryable<SmsMessage> SearchHistory(IQueryable<SmsMessage> messages, IQueryable<Order> orders, string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return messages;

        string term = search.Trim();
        string normalized = CustomerOtpService.NormalizeDigits(term);
        string phone = string.Concat(normalized.Where(c => !char.IsWhiteSpace(c) && c is not '-' and not '(' and not ')'));
        if (phone.StartsWith("+98", StringComparison.Ordinal))
            phone = "0" + phone[3..];
        else if (phone.StartsWith("0098", StringComparison.Ordinal))
            phone = "0" + phone[4..];
        else if (phone.Length == 12 && phone.StartsWith("989", StringComparison.Ordinal))
            phone = "0" + phone[2..];

        // The persisted event key starts with "order:{id:N}:" for every order status.
        IQueryable<Order> matchingOrders = orders.Where(order => order.Number == normalized
            || order.TrackingCode == term || order.TrackingCode == normalized);
        return messages.Where(message => message.Mobile == phone || matchingOrders.Any(order =>
            message.EventKey.StartsWith("order:" + order.Id.ToString().Replace("-", "").ToLower() + ":")));
    }
}
