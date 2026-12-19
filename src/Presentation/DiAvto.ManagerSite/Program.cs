using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using DiAvto.ManagerSite.Components;
using DiAvto.ManagerSite.Components.Account;
using DiAvto.ManagerSite.Data;
using DiAvto.ManagerSite.Data.Seed;
using DiAvto.Application.Access;
using DiAvto.ManagerSite.Features.Audit;
using DiAvto.ManagerSite.Features.Cards;
using DiAvto.ManagerSite.Features.Catalog;
using DiAvto.ManagerSite.Features.CatalogTable;
using DiAvto.ManagerSite.Features.Currency;
using DiAvto.ManagerSite.Features.Listings;
using DiAvto.ManagerSite.Features.Marketplaces;
using DiAvto.ManagerSite.Features.Marketplaces.Autolife;
using DiAvto.ManagerSite.Features.Marketplaces.Che168;
using DiAvto.ManagerSite.Features.Marketplaces.Dongchedi;
using DiAvto.ManagerSite.Features.Marketplaces.Encar;
using DiAvto.Application.Pricing;
using DiAvto.Application.Search;
using DiAvto.ManagerSite.Features.Settings;
using DiAvto.ManagerSite.Features.Translation;
using DiAvto.Infrastructure;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var culture = CultureInfo.GetCultureInfo("ru-RU");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddHttpContextAccessor();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.AddDiAvtoInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = false;
        options.User.RequireUniqueEmail = false;
        options.Password.RequiredLength = 5;
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireUppercase = false;
        options.Password.RequireNonAlphanumeric = false;
        options.Lockout.MaxFailedAccessAttempts = 8;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(10);
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<DiAvtoDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<ApplicationUserClaimsPrincipalFactory>()
    .AddErrorDescriber<RussianIdentityErrorDescriber>();

var authorization = builder.Services.AddAuthorizationBuilder();
authorization.AddPolicy("AdminOnly", policy => policy.RequireRole("Admin"));
authorization.AddPolicy(AdminPageAccess.PanelPolicy, policy =>
    policy.RequireAssertion(context => AdminPageAccess.HasAnyPage(context.User)));

foreach (var page in AdminPageAccess.Pages)
{
    authorization.AddPolicy(AdminPageAccess.Policy(page.Key), policy =>
        policy.RequireAssertion(context => AdminPageAccess.HasPage(context.User, page.Key)));
}

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

builder.Services.Configure<Che168Options>(builder.Configuration.GetSection(Che168Options.SectionName));
builder.Services.Configure<AutolifeOptions>(builder.Configuration.GetSection(AutolifeOptions.SectionName));
builder.Services.Configure<EncarOptions>(builder.Configuration.GetSection(EncarOptions.SectionName));
builder.Services.Configure<CurrencyOptions>(builder.Configuration.GetSection(CurrencyOptions.SectionName));
builder.Services.Configure<SearchOptions>(builder.Configuration.GetSection(SearchOptions.SectionName));
builder.Services.Configure<SeedOptions>(builder.Configuration.GetSection(SeedOptions.SectionName));

builder.Services.AddHttpClient("che168", (sp, client) =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Che168Options>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 10, 120));
    client.DefaultRequestHeaders.UserAgent.ParseAdd(options.UserAgent);
    client.DefaultRequestHeaders.Referrer = new Uri(options.Referer);
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
    client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.6");
    client.DefaultRequestHeaders.Add("Origin", "https://m.che168.com");
});

builder.Services.AddHttpClient("cbr", client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("DiAvto/1.29 (+https://diautogo.ru)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/xml,text/xml,*/*");
});

builder.Services.AddHttpClient<MyMemoryTranslationService>(client =>
{
    client.BaseAddress = new Uri("https://api.mymemory.translated.net/");
    client.Timeout = TimeSpan.FromSeconds(40);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("DiAvto/1.29 (+https://diautogo.ru)");
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});

builder.Services.AddHttpClient("encar", (sp, client) =>
{
    var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<EncarOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Clamp(options.TimeoutSeconds, 10, 120));
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.Referrer = new Uri("https://www.encar.com/");
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ko-KR,ko;q=0.9,en;q=0.6");
});

builder.Services.AddHttpClient("dongchedi", client =>
{
    client.Timeout = TimeSpan.FromSeconds(35);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
    client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.6");
});

builder.Services.AddScoped<Che168ApiClient>();
builder.Services.AddScoped<IMarketplaceClient>(sp => sp.GetRequiredService<Che168ApiClient>());
builder.Services.AddScoped<AutolifeClient>();
builder.Services.AddScoped<IMarketplaceClient>(sp => sp.GetRequiredService<AutolifeClient>());
builder.Services.AddScoped<EncarClient>();
builder.Services.AddScoped<IMarketplaceClient>(sp => sp.GetRequiredService<EncarClient>());
builder.Services.AddScoped<DongchediClient>();
builder.Services.AddScoped<IMarketplaceClient>(sp => sp.GetRequiredService<DongchediClient>());
builder.Services.AddScoped<IMarketplaceClientFactory, MarketplaceClientFactory>();

builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<CbrCurrencyClient>();
builder.Services.AddScoped<CurrencyService>();
builder.Services.AddScoped<SearchExecutionService>();
builder.Services.AddSingleton<SearchProgressStore>();
builder.Services.AddSingleton<SearchJobQueue>();
builder.Services.AddHostedService<SearchBackgroundService>();
builder.Services.AddScoped<ListingService>();
builder.Services.AddHostedService<CarParametersBackfillService>();
builder.Services.AddScoped<CatalogTableService>();
builder.Services.AddScoped<ClientCardService>();
builder.Services.AddScoped<ServiceTariffService>();
builder.Services.AddScoped<AppSettingsService>();
builder.Services.AddScoped<AuditService>();

builder.Services.AddHostedService<CurrencyRateUpdater>();
builder.Services.AddHostedService<CatalogWarmupService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    if (builder.Configuration.GetValue("Https:Enabled", true))
    {
        app.UseHsts();
    }
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.Use(async (context, next) =>
{
    // Images are hotlinked from the source CDN; it rejects requests with a localhost referer.
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});
if (!app.Environment.IsDevelopment() && builder.Configuration.GetValue("Https:Enabled", true))
{
    app.UseHttpsRedirection();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapAdditionalIdentityEndpoints();

app.MapGet("/cars/{id:int}/photos.zip", async (
    int id,
    DiAvtoDbContext db,
    IHttpClientFactory httpClientFactory,
    CancellationToken cancellationToken) =>
{
    var listing = await db.CarListings
        .AsNoTracking()
        .Include(x => x.Photos)
        .FirstOrDefaultAsync(x => x.Id == id, cancellationToken);

    if (listing is null)
    {
        return Results.NotFound();
    }

    var urls = listing.Photos
        .OrderBy(x => x.SortOrder)
        .Select(x => x.Url)
        .Where(x => !string.IsNullOrWhiteSpace(x))
        .Distinct(StringComparer.Ordinal)
        .ToList();

    if (urls.Count == 0 && !string.IsNullOrWhiteSpace(listing.ImageUrl))
    {
        urls.Add(listing.ImageUrl);
    }

    if (urls.Count == 0)
    {
        return Results.NotFound();
    }

    using var archiveStream = new MemoryStream();
    var added = 0;

    using (var archive = new ZipArchive(archiveStream, ZipArchiveMode.Create, leaveOpen: true))
    {
        var client = httpClientFactory.CreateClient();

        for (var index = 0; index < urls.Count; index++)
        {
            try
            {
                using var response = await client.GetAsync(
                    urls[index],
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    continue;
                }

                var extension = Path.GetExtension(new Uri(urls[index]).AbsolutePath);
                if (string.IsNullOrWhiteSpace(extension) || extension.Length > 6)
                {
                    extension = ".jpg";
                }

                var entry = archive.CreateEntry($"photo-{index + 1:00}{extension}", CompressionLevel.Fastest);
                await using var entryStream = entry.Open();
                await response.Content.CopyToAsync(entryStream, cancellationToken);
                added++;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // Одно битое фото не должно ломать весь архив.
            }
        }
    }

    if (added == 0)
    {
        return Results.NotFound();
    }

    return Results.File(
        archiveStream.ToArray(),
        "application/zip",
        $"car-{id}-photos.zip");
}).RequireAuthorization();

app.MapGet("/admin/catalog-table/export.{format}", async (
    string format,
    string? q,
    string? country,
    int? year,
    string? source,
    int? request,
    CatalogTableService catalogTable,
    CancellationToken cancellationToken) =>
{
    var filter = new CatalogTableFilter(q, country, year, source, request);
    var entries = await catalogTable.GetAllAsync(filter, cancellationToken);
    var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
    var suffix = request is null ? "" : $"-search-{request}";

    if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
    {
        return Results.File(
            CatalogExportService.BuildCsv(entries),
            "text/csv; charset=utf-8",
            $"svodnaya-tablica{suffix}-{stamp}.csv");
    }

    if (string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase))
    {
        return Results.File(
            CatalogExportService.BuildXlsx(entries),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            $"svodnaya-tablica{suffix}-{stamp}.xlsx");
    }

    return Results.NotFound();
}).RequireAuthorization(AdminPageAccess.Policy("catalogtable"));

app.MapGet("/healthz", async (DiAvtoDbContext db, CurrencyService currency, CancellationToken cancellationToken) =>
{
    var rate = await currency.GetCurrentAsync(cancellationToken: cancellationToken);
    return Results.Ok(new
    {
        status = "ok",
        utc = DateTimeOffset.UtcNow,
        database = await db.Database.CanConnectAsync(cancellationToken),
        cnyRub = rate.Rate,
        rateSource = rate.Source,
        rateDate = rate.EffectiveDate
    });
}).AllowAnonymous();

await DbSeeder.InitializeAsync(app.Services);
await DatabaseInitializer.InitializeAsync(
    app.Services,
    seedPublicContent: false,
    seedCatalogEntries: true);

app.Run();


