using System.Net.Http.Headers;
using DiAvto.Infrastructure;
using DiAvto.Infrastructure.Persistence;
using DiAvto.Infrastructure.Services;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Serilog;
using Serilog.Events;

var builder = WebApplication.CreateBuilder(args);

builder.Logging.ClearProviders();
builder.Services.AddDiAvtoLogging(builder.Configuration, "DiAvto.MainSite");

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddDiAvtoInfrastructure(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0} ms";
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        var ip = httpContext.Connection.RemoteIpAddress;
        if (ip is not null && ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        diagnosticContext.Set("UserName", httpContext.User?.Identity?.Name ?? "anonymous");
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

        if (httpContext.Request.Path.StartsWithSegments("/health"))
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

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);

    if (builder.Configuration.GetValue("Https:Enabled", true))
    {
        app.UseHsts();
        app.UseHttpsRedirection();
    }
}

app.Use(async (context, next) =>
{
    // Фото автомобилей из che168 отдаются по внешним ссылкам и могут
    // отклонять запросы с чужим Referer.
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

app.UseStaticFiles();
app.UseAntiforgery();

app.MapGet("/health", () => Results.Text("OK"));

app.MapGet("/card/{publicId}/photos.zip", async (
    string publicId,
    HttpContext http,
    DiAvtoDbContext db,
    CarPhotoDownloader photoDownloader,
    ILoggerFactory loggerFactory,
    CancellationToken cancellationToken) =>
{
    var logger = loggerFactory.CreateLogger("ClientCardPhotos");
    var card = await db.ClientCards
        .AsNoTracking()
        .Include(x => x.CarListing)
            .ThenInclude(x => x.Photos)
        .FirstOrDefaultAsync(x => x.PublicId == publicId && x.IsActive, cancellationToken);

    if (card is null)
    {
        return Results.NotFound();
    }

    var listing = card.CarListing;
    var urls = CarPhotoDownloader.NormalizeUrls(
        listing.Photos.OrderBy(x => x.SortOrder).Select(x => x.Url),
        listing.ImageUrl);

    if (urls.Count == 0)
    {
        return Results.NotFound();
    }

    logger.LogInformation(
        "Публичная карточка {PublicId}: скачивание архива фото ({Count} шт.).",
        publicId,
        urls.Count);

    http.Response.ContentType = "application/zip";
    http.Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
    {
        FileName = $"car-photos-{publicId}.zip",
        FileNameStar = $"car-photos-{publicId}.zip"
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
        "Публичная карточка {PublicId}: архив фото сформирован ({Added} из {Total}).",
        publicId,
        added,
        urls.Count);

    return Results.Empty;
}).AllowAnonymous();

app.MapGet("/card/{publicId}/photos/{index:int}", async (
    string publicId,
    int index,
    DiAvtoDbContext db,
    CarPhotoDownloader photoDownloader,
    ILoggerFactory loggerFactory,
    CancellationToken cancellationToken) =>
{
    var logger = loggerFactory.CreateLogger("ClientCardPhotos");
    var card = await db.ClientCards
        .AsNoTracking()
        .Include(x => x.CarListing)
            .ThenInclude(x => x.Photos)
        .FirstOrDefaultAsync(x => x.PublicId == publicId && x.IsActive, cancellationToken);

    if (card is null)
    {
        return Results.NotFound();
    }

    var listing = card.CarListing;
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

    logger.LogInformation(
        "Публичная карточка {PublicId}: скачано фото {Number} из {Total}.",
        publicId,
        index + 1,
        urls.Count);

    return Results.File(
        photo.Bytes,
        photo.ContentType,
        CarPhotoDownloader.BuildPhotoFileName("car-photo", index, photo.Extension));
}).AllowAnonymous();

app.MapRazorComponents<DiAvto.MainSite.Components.App>()
    .AddInteractiveServerRenderMode();

app.Run();
