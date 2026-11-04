using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace MerdasGold.Features.Pricing.Services;

internal static class BaleRateImage
{
    private static readonly (string Key, string Label)[] Rows =
    [
        ("YekGram18", "هر گرم طلای ۱۸ عیار"), ("Dollar", "دلار آمریکا"),
        ("SekehEmam", "سکه امامی"), ("SekehTamam", "سکه بهار آزادی"),
        ("SekehNim", "نیم سکه"), ("SekehRob", "ربع سکه")
    ];

    internal static bool HasRequiredRates(MarketRateSnapshot market) =>
        market.Prices.ContainsKey("YekGram18") && market.Prices.ContainsKey("Dollar")
        && Rows.Skip(2).Any(row => market.Prices.ContainsKey(row.Key));

    internal static async Task<byte[]> RenderAsync(MarketRateSnapshot market, string webRoot, string? browserPath, CancellationToken ct)
    {
        var font = await File.ReadAllBytesAsync(Path.Combine(webRoot, "assets", "fonts", "Vazirmatn-variable.woff2"), ct);
        var directory = Directory.CreateTempSubdirectory("merdas-bale-");
        try
        {
            var htmlPath = Path.Combine(directory.FullName, "rates.html");
            var imagePath = Path.Combine(directory.FullName, "rates.png");
            await File.WriteAllTextAsync(htmlPath, BuildHtml(market, Convert.ToBase64String(font)), ct);

            if (string.IsNullOrWhiteSpace(browserPath))
                browserPath = OperatingSystem.IsWindows()
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Edge", "Application", "msedge.exe")
                    : "chromium";
            var start = new ProcessStartInfo(browserPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            foreach (var argument in new[]
            {
                "--headless", "--disable-gpu", "--no-first-run", "--disable-background-networking",
                "--hide-scrollbars", "--force-device-scale-factor=1", "--window-size=960,880",
                "--virtual-time-budget=2000", $"--user-data-dir={directory.FullName}",
                $"--screenshot={imagePath}", new Uri(htmlPath).AbsoluteUri
            })
                start.ArgumentList.Add(argument);

            using var browser = Process.Start(start) ?? throw new InvalidOperationException("Unable to start the image renderer.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var diagnostics = browser.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await browser.WaitForExitAsync(timeout.Token);
                await diagnostics;
                if (browser.ExitCode != 0 || !File.Exists(imagePath))
                    throw new InvalidOperationException($"Image renderer exited with code {browser.ExitCode}.");
                return await File.ReadAllBytesAsync(imagePath, ct);
            }
            finally
            {
                if (!browser.HasExited)
                {
                    browser.Kill(entireProcessTree: true);
                    await browser.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string BuildHtml(MarketRateSnapshot market, string font)
    {
        var time = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(market.SourceUtc, DateTimeKind.Utc), BaleSendSchedule.Tehran);
        var persian = (CultureInfo)CultureInfo.GetCultureInfo("fa-IR").Clone();
        persian.DateTimeFormat.Calendar = new PersianCalendar();
        var rows = new StringBuilder();
        foreach (var (key, label) in Rows)
        {
            if (market.Prices.TryGetValue(key, out var value))
                rows.Append($"<tr><th scope=\"row\">{label}</th><td>{value.ToString("N0", persian)}</td></tr>");
        }

        return $$"""
            <!doctype html>
            <html lang="fa" dir="rtl"><head><meta charset="utf-8"><title>نرخ بازار مرداس گلد</title>
            <style>
                @font-face { font-family: Vazirmatn; src: url(data:font/woff2;base64,{{font}}); font-weight: 100 900; }
                * { box-sizing: border-box; }
                body { margin: 0; width: 960px; height: 880px; padding: 52px 64px; background: #192220; color: #fbf7ed; font: 30px Vazirmatn, sans-serif; }
                header { border-top: 4px solid #d4b478; padding-top: 22px; }
                header p { color: #ebcc93; margin: 0; font-size: 24px; }
                h1 { font-size: 48px; margin: 4px 0 20px; }
                table { width: 100%; border-collapse: collapse; }
                th, td { border-bottom: 1px solid #64716a; padding: 10px 0; text-align: right; }
                thead th { color: #ebcc93; font-size: 22px; }
                th[scope=row] { font-weight: 500; }
                td, thead th:last-child { text-align: left; font-variant-numeric: tabular-nums; }
                footer { margin-top: 22px; color: #dfded5; font-size: 22px; }
            </style></head><body>
            <header><p>مرداس گلد</p><h1>نرخ طلا، دلار و سکه</h1></header>
            <table><thead><tr><th scope="col">دارایی</th><th scope="col">قیمت به تومان</th></tr></thead><tbody>{{rows}}</tbody></table>
            <footer>آخرین به‌روزرسانی نرخ‌ها <bdi>{{time.ToString("yyyy/MM/dd · HH:mm", persian)}}</bdi> به وقت تهران</footer>
            </body></html>
            """;
    }
}
