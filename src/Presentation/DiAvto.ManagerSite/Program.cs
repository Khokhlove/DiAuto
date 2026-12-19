using System.Globalization;
using System.Net.Http.Headers;
using DiAvto.ManagerSite.Components;
using DiAvto.ManagerSite.Components.Account;
using DiAvto.ManagerSite.Data;
using DiAvto.ManagerSite.Data.Seed;
using DiAvto.Application.Access;
using DiAvto.ManagerSite.Features.Access;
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
using DiAvto.Infrastructure.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

var culture = CultureInfo.GetCultureInfo("ru-RU");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
builder.Services.AddDiAvtoLogging(builder.Configuration, "DiAvto.ManagerSite");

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

// Transient: каждый компонент/операция получает собственный экземпляр сервиса и DbContext,
// чтобы параллельные запросы из Blazor-компонентов не конфликтовали на одном контексте.
builder.Services.AddTransient<Che168ApiClient>();
builder.Services.AddTransient<IMarketplaceClient>(sp => sp.GetRequiredService<Che168ApiClient>());
builder.Services.AddTransient<AutolifeClient>();
builder.Services.AddTransient<IMarketplaceClient>(sp => sp.GetRequiredService<AutolifeClient>());
builder.Services.AddTransient<EncarClient>();
builder.Services.AddTransient<IMarketplaceClient>(sp => sp.GetRequiredService<EncarClient>());
builder.Services.AddTransient<DongchediClient>();
builder.Services.AddTransient<IMarketplaceClient>(sp => sp.GetRequiredService<DongchediClient>());
builder.Services.AddTransient<IMarketplaceClientFactory, MarketplaceClientFactory>();

builder.Services.AddTransient<CatalogService>();
builder.Services.AddTransient<CbrCurrencyClient>();
builder.Services.AddTransient<CurrencyService>();
builder.Services.AddTransient<SearchExecutionService>();
builder.Services.AddSingleton<SearchProgressStore>();
builder.Services.AddSingleton<SearchJobQueue>();
builder.Services.AddHostedService<SearchBackgroundService>();
builder.Services.AddTransient<ListingService>();
builder.Services.AddHostedService<CarParametersBackfillService>();
builder.Services.AddTransient<CatalogTableService>();
builder.Services.AddTransient<ClientCardService>();
builder.Services.AddTransient<ServiceTariffService>();
builder.Services.AddTransient<AppSettingsService>();
builder.Services.AddTransient<AuditService>();
builder.Services.AddTransient<AccessService>();

builder.Services.AddHostedService<CurrencyRateUpdater>();
builder.Services.AddHostedService<CatalogWarmupService>();

var app = builder.Build();

app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("UserName", httpContext.User?.Identity?.Name ?? "anonymous");
        var ip = httpContext.Connection.RemoteIpAddress;
        if (ip is not null && ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        diagnosticContext.Set("ClientIp", ip?.ToString() ?? "-");
        diagnosticContext.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());
        diagnosticContext.Set("Host", httpContext.Request.Host.Value);
        diagnosticContext.Set("RequestId", httpContext.TraceIdentifier);
    };
    options.GetLevel = (httpContext, _, exception) =>
    {
        if (exception is not null)
        {
            return LogEventLevel.Error;
        }

        if (httpContext.Request.Path.StartsWithSegments("/healthz"))
        {
            return LogEventLevel.Debug;
        }

        if (httpContext.Response.StatusCode >= 500)
        {
            return LogEventLevel.Error;
        }

        if (httpContext.Response.StatusCode >= 400)
        {
            return LogEventLevel.Warning;
        }

        return LogEventLevel.Information;
    };
});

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
    HttpContext http,
    DiAvtoDbContext db,
    CarPhotoDownloader photoDownloader,
    AuditService audit,
    ILoggerFactory loggerFactory,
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

    var urls = CarPhotoDownloader.NormalizeUrls(
        listing.Photos.OrderBy(x => x.SortOrder).Select(x => x.Url),
        listing.ImageUrl);

    if (urls.Count == 0)
    {
        return Results.NotFound();
    }

    await audit.LogAsync(
        "photos.zip",
        $"Скачивание фото автомобиля #{id} ({listing.BrandName} {listing.SeriesName}): {urls.Count} фото.",
        cancellationToken);

    var logger = loggerFactory.CreateLogger("PhotoArchive");
    http.Response.ContentType = "application/zip";
    http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
    {
        FileName = $"car-{id}-photos.zip",
        FileNameStar = $"car-{id}-photos.zip"
    }.ToString();
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers.XContentTypeOptions = "nosniff";
    http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
    // ZipArchive пишет заголовки синхронно; разрешаем синхронный ввод-вывод только для этого ответа.
    if (http.Features.Get<IHttpBodyControlFeature>() is { } bodyControl)
    {
        bodyControl.AllowSynchronousIO = true;
    }

    var added = await photoDownloader.WriteZipAsync(http.Response.Body, urls, cancellationToken);
    logger.LogInformation(
        "Архив фото автомобиля #{ListingId} сформирован: {Added} из {Total}.",
        id,
        added,
        urls.Count);

    return Results.Empty;
}).RequireAuthorization();

app.MapGet("/cars/{id:int}/photos/{index:int}", async (
    int id,
    int index,
    DiAvtoDbContext db,
    CarPhotoDownloader photoDownloader,
    AuditService audit,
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

    var urls = CarPhotoDownloader.NormalizeUrls(
        listing.Photos.OrderBy(x => x.SortOrder).Select(x => x.Url),
        listing.ImageUrl);

    if (index < 0 || index >= urls.Count)
    {
        return Results.NotFound();
    }

    var photo = await photoDownloader.DownloadAsync(urls[index], cancellationToken);
    if (photo is null)
    {
        return Results.NotFound();
    }

    await audit.LogAsync(
        "photo.download",
        $"Скачивание фото #{index + 1} автомобиля #{id} ({listing.BrandName} {listing.SeriesName}).",
        cancellationToken);

    return Results.File(
        photo.Bytes,
        photo.ContentType,
        CarPhotoDownloader.BuildPhotoFileName($"car-{id}", index, photo.Extension));
}).RequireAuthorization();

app.MapGet("/admin/catalog-table/export.{format}", async (
    string format,
    string? q,
    string? country,
    int? year,
    string? source,
    int? request,
    CatalogTableService catalogTable,
    AuditService audit,
    CancellationToken cancellationToken) =>
{
    var filter = new CatalogTableFilter(q, country, year, source, request);
    var entries = await catalogTable.GetAllAsync(filter, cancellationToken);
    var stamp = DateTime.UtcNow.ToString("yyyy-MM-dd");
    var suffix = request is null ? "" : $"-search-{request}";

    await audit.LogAsync(
        "catalogtable.export",
        $"Экспорт сводной таблицы ({format}, записей: {entries.Count}, поиск: {q ?? "-"}, страна: {country ?? "-"}, год: {year?.ToString() ?? "-"}, источник: {source ?? "-"}, заявка: {request?.ToString() ?? "-"}).",
        cancellationToken);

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
        provider = db.Database.IsNpgsql() ? "postgres" : "sqlite",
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


