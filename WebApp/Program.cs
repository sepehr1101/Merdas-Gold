using MerdasGold.Features;
using MerdasGold.Features.Authentication;
using MerdasGold.Features.Authentication.Data;
using MerdasGold.Features.Authentication.Entities;
using MerdasGold.Features.Content;
using MerdasGold.Features.Content.Data;
using MerdasGold.Features.Content.Services;
using MerdasGold.Features.Catalog;
using MerdasGold.Features.Catalog.Services;
using MerdasGold.Features.Catalog.Data;
using MerdasGold.Features.Common.Localization;
using MerdasGold.Features.Persistence;
using MerdasGold.Features.Settings.Services;
using MerdasGold.Features.OperationLogs.Services;
using MerdasGold.Features.Settings;
using MerdasGold.Features.StoreInformation;
using MerdasGold.Features.StoreInformation.Data;
using MerdasGold.Features.StoreInformation.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MudBlazor;
using MudBlazor.Services;
using MerdasGold.Features.Pricing.Services;
using MerdasGold.Features.Diagnostics.Services;
using MerdasGold.Features.Layout.Storefront;
using MerdasGold.Features.Customers;
using MerdasGold.Features.Customers.Services;
using MerdasGold.Features.Orders.Services;
using System.Threading.RateLimiting;
using MerdasGold.Features.Sms.Services;
using Microsoft.AspNetCore.DataProtection;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddRazorComponents()
    .AddInteractiveServerComponents().AddHubOptions(options => options.MaximumReceiveMessageSize = 256 * 1024);

builder.Services.AddCascadingAuthenticationState();

builder.Services.AddMudServices();
builder.Services.AddTransient<MudLocalizer, PersianMudLocalizer>();
builder.Services.AddScoped<StorefrontUiState>();

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' was not found.");

builder.Services.AddDbContextFactory<MerdasGoldDbContext>(options =>
    options.UseSqlServer(connectionString));

builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.Password.RequiredLength = 12;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<MerdasGoldDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/login";
    options.AccessDeniedPath = "/login";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromMinutes(60);
    options.Events.OnRedirectToLogin = context =>
    {
        var path = context.Request.Path.Value ?? "/";
        context.Response.Redirect(CustomerEndpoints.IsCustomerPath(path)
            ? "/customer/login?returnUrl=" + Uri.EscapeDataString(CustomerEndpoints.SafeReturn(path))
            : context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        var path = context.Request.Path.Value ?? "/";
        context.Response.Redirect(CustomerEndpoints.IsCustomerPath(path)
            ? "/customer/login?returnUrl=" + Uri.EscapeDataString(CustomerEndpoints.SafeReturn(path))
            : context.RedirectUri);
        return Task.CompletedTask;
    };
});

builder.Services.AddAuthorization(options => options.AddPolicy("Customer", policy => policy.RequireAuthenticatedUser().RequireClaim(CustomerEndpoints.CustomerClaim)));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => new SmsSecretStore(DataProtectionProvider.Create(
    new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "Sms-Keys")), options =>
    {
        options.SetApplicationName("MerdasGold.Sms");
        if (OperatingSystem.IsWindows()) options.ProtectKeysWithDpapi();
    })));
builder.Services.AddSingleton<SmsIrGateway>();
builder.Services.AddSingleton<ISmsProviper, SmsIrProvider>();
builder.Services.AddScoped<SmsSettingsService>();
builder.Services.AddScoped<SmsQueueProcessor>();
builder.Services.AddHostedService<SmsWorker>();
builder.Services.AddHttpClient("sms-ir", client =>
{
    client.BaseAddress = new Uri("https://api.sms.ir/v1/");
    client.Timeout = TimeSpan.FromSeconds(30);
    client.MaxResponseContentBufferSize = 65536;
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<CustomerOtpService>();
builder.Services.AddScoped<CustomerSession>();
builder.Services.AddScoped<CustomerAddressService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddHostedService<OrderReservationWorker>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("customer-auth", http => RateLimitPartition.GetFixedWindowLimiter(
        http.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 20, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});
builder.Services.AddScoped<AdminAccountSeeder>();
builder.Services.AddScoped<UserAdministrationService>();
builder.Services.AddScoped<OperationLogService>();
builder.Services.AddSingleton<SecuritySettingsRuntimeApplier>();
builder.Services.AddScoped<SecuritySettingsService>();
builder.Services.AddScoped<StoreInformationService>();
builder.Services.AddScoped<StoreInformationSeeder>();
builder.Services.AddScoped<ContentManagementService>();
builder.Services.AddScoped<BlogService>();
builder.Services.AddScoped<BlogSeeder>();
builder.Services.AddScoped<ContentSeeder>();
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<StorefrontCatalogService>();
builder.Services.AddScoped<DeepSeekProductSearchService>();
builder.Services.AddScoped<CatalogDemoSeeder>();
builder.Services.AddMemoryCache();
builder.Services.AddDataProtection();
builder.Services.AddHttpClient("deepseek-search", client =>
{
    client.BaseAddress = new Uri("https://api.deepseek.com/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.MaxResponseContentBufferSize = 65536;
}).RemoveAllLoggers();
builder.Services.AddHttpClient("taban-gohar", client =>
{
    client.BaseAddress = new Uri("https://webservice.tgnsrv.ir/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.MaxResponseContentBufferSize = 65536;
}).RemoveAllLoggers(); // Provider credentials are in the URL path; never log request URLs.
builder.Services.AddHttpClient("navasan", client =>
{
    client.BaseAddress = new Uri("https://api.navasan.tech/");
    client.Timeout = TimeSpan.FromSeconds(15);
    client.MaxResponseContentBufferSize = 65536;
}).RemoveAllLoggers(); // Provider credentials are in its query string; never log request URLs.
builder.Services.AddSingleton<GoldRateService>();
builder.Services.AddScoped<ProductQuoteService>();
builder.Services.AddScoped<PricingAdminService>();
builder.Services.AddHostedService<GoldRateWorker>();
builder.Services.AddSingleton<BaleRatePublisher>();
builder.Services.AddHostedService<BaleRateWorker>();
builder.Services.AddHttpClient("bale-rates", client =>
{
    client.BaseAddress = new Uri("https://tapi.bale.ai/");
    client.Timeout = TimeSpan.FromSeconds(25);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<EitaaRateClient>();
builder.Services.AddSingleton<EitaaRatePublisher>();
builder.Services.AddHostedService<EitaaRateWorker>();
builder.Services.AddHttpClient("eitaa-rates", client =>
{
    client.BaseAddress = new Uri("https://eitaayar.ir/api/");
    client.Timeout = TimeSpan.FromSeconds(25);
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
    .RemoveAllLoggers();
builder.Services.AddSingleton<ErrorJournal>();
builder.Services.AddSingleton<ILoggerProvider, CircuitErrorLoggerProvider>();
builder.Services.AddHostedService<ErrorJournalWorker>();

var app = builder.Build();

try
{
    await using var scope = app.Services.CreateAsyncScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<MerdasGoldDbContext>();
    await dbContext.Database.MigrateAsync();
    await scope.ServiceProvider.GetRequiredService<StoreInformationSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<ContentSeeder>().SeedAsync();
    await scope.ServiceProvider.GetRequiredService<SecuritySettingsService>().ApplyCurrentSettingsAsync();
    await scope.ServiceProvider.GetRequiredService<AdminAccountSeeder>().SeedAsync();
    var seedDemoOnStartup = app.Configuration.GetValue<bool>("DemoContent:SeedOnStartup");
    if (seedDemoOnStartup || args.Contains("--seed-blog", StringComparer.OrdinalIgnoreCase))
        Console.WriteLine($"Seeded {await scope.ServiceProvider.GetRequiredService<BlogSeeder>().SeedAsync()} blog posts.");
    if (seedDemoOnStartup || args.Contains("--seed-demo-catalog", StringComparer.OrdinalIgnoreCase))
    {
        var count = await scope.ServiceProvider.GetRequiredService<CatalogDemoSeeder>().SeedAsync();
        var demoDb = scope.ServiceProvider.GetRequiredService<MerdasGoldDbContext>();
        var demoProducts = demoDb.Set<MerdasGold.Features.Catalog.Entities.Product>()
            .Where(x => x.Code.StartsWith("DEMO-"));
        var byCategory = await demoProducts.GroupBy(x => x.PrimaryCategory!.Name)
            .Select(x => new { Category = x.Key, Count = x.Count() }).ToListAsync();
        Console.WriteLine($"Seeded {count} new demo products; {byCategory.Sum(x => x.Count)} total.");
        foreach (var item in byCategory) Console.WriteLine($"{item.Category}: {item.Count}");
    }
}
catch (Exception exception)
{
    var journal = app.Services.GetRequiredService<ErrorJournal>();
    journal.Write(journal.Create(exception, "Startup"));
    throw;
}

app.UseExceptionHandler("/error", createScopeForErrors: true);
app.UseMiddleware<ErrorCaptureMiddleware>();
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/status/{0}", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapAuthenticationEndpoints();
app.MapCustomerEndpoints();
app.MapSettingsEndpoints();
app.MapStoreInformationEndpoints();
app.MapContentEndpoints();
app.MapCatalogEndpoints();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

if (!args.Contains("--seed-demo-catalog", StringComparer.OrdinalIgnoreCase) && !args.Contains("--seed-blog", StringComparer.OrdinalIgnoreCase)) app.Run();
