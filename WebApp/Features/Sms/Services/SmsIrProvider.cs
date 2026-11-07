using MerdasGold.Features.Customers.Services;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Sms.Entities;
using Microsoft.EntityFrameworkCore;

namespace MerdasGold.Features.Sms.Services;

public sealed class SmsIrProvider(IDbContextFactory<MerdasGoldDbContext> factory, SmsSecretStore secrets, SmsIrGateway gateway) : ISmsProviper
{
    public async Task Send(string mobile, string message, CancellationToken cancellationToken = default)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        var settings = await db.Set<SmsSettings>().AsNoTracking().SingleAsync(cancellationToken);
        if (!settings.Enabled || !settings.OtpEnabled || string.IsNullOrEmpty(settings.ProtectedApiKey) || string.IsNullOrEmpty(settings.SenderLine))
            throw new InvalidOperationException("ارسال کد ورود فعال نیست؛ با پشتیبانی فروشگاه تماس بگیرید.");
        var result = await gateway.SendAsync(secrets.Unprotect(settings.ProtectedApiKey), settings.SenderLine, new(mobile, message), cancellationToken);
        if (!result.Accepted) throw new InvalidOperationException("ارسال کد ورود تأیید نشد. لطفاً یک دقیقه دیگر دوباره تلاش کنید.");
    }
}
