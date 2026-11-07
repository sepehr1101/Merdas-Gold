namespace MerdasGold.Features.Pricing.Services;

internal static class EitaaDeliverySchedule
{
    internal static bool IsDue(bool enabled, string? configuredTimes, DateTime slotUtc, DateTime nowUtc) =>
        enabled
        && BaleSendSchedule.TryParse(configuredTimes ?? BaleSendSchedule.DefaultTimes, out var times)
        && BaleSendSchedule.DueSlots(times, nowUtc).Contains(slotUtc);
}
