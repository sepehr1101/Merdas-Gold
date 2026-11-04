using System.Globalization;

namespace MerdasGold.Features.Pricing.Services;

internal static class BaleSendSchedule
{
    internal const string DefaultTimes = "12:00\n18:00";
    internal static readonly TimeSpan DeliveryWindow = TimeSpan.FromMinutes(10);
    internal static readonly TimeZoneInfo Tehran = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tehran");

    internal static bool TryParse(string input, out SortedSet<TimeOnly> times)
    {
        times = [];
        if (input.Length > 12000) return false;
        foreach (var entry in input.Split(['\r', '\n', ',', '،'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var normalized = new string(entry.Select(c => c switch
            {
                >= '۰' and <= '۹' => (char)('0' + c - '۰'),
                >= '٠' and <= '٩' => (char)('0' + c - '٠'),
                _ => c
            }).ToArray());
            if (!TimeOnly.TryParseExact(normalized, ["HH:mm", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                return false;
            times.Add(time);
        }
        return times.Count > 0;
    }

    internal static string Format(IEnumerable<TimeOnly> times) =>
        string.Join('\n', times.Select(time => time.ToString("HH:mm", CultureInfo.InvariantCulture)));

    internal static IEnumerable<DateTime> DueSlots(IEnumerable<TimeOnly> times, DateTime nowUtc)
    {
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, Tehran);
        foreach (var time in times)
        {
            var localSlot = localNow.Date.Add(time.ToTimeSpan());
            if (localSlot > localNow) localSlot = localSlot.AddDays(-1);
            var slot = TimeZoneInfo.ConvertTimeToUtc(localSlot, Tehran);
            if (nowUtc - slot < DeliveryWindow) yield return slot;
        }
    }
}
