using System.Net;
using DiAvto.Application.Public;
using DiAvto.Infrastructure.Logging;
using DiAvto.Infrastructure.Persistence;
using DiAvto.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DiAvto.Infrastructure;

public static class InfrastructureServiceCollectionExtensions
{
    public const string PostgresProvider = "Postgres";
    public const string SqliteProvider = "Sqlite";

    public static IServiceCollection AddDiAvtoInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string? contentRoot = null)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        var provider = ResolveDatabaseProvider(configuration, connectionString);

        if (provider == PostgresProvider)
        {
            connectionString ??= "Host=127.0.0.1;Port=5432;Database=diavto;Username=diavto;Password=diavto";
            services.AddDbContext<DiAvtoDbContext>(
                options => options.UseNpgsql(connectionString),
                ServiceLifetime.Transient,
                ServiceLifetime.Transient);
        }
        else
        {
            connectionString ??= "Data Source=Data/diavto.db;Cache=Shared";
            var sqlite = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString);
            if (!string.IsNullOrWhiteSpace(sqlite.DataSource) && !Path.IsPathRooted(sqlite.DataSource))
            {
                var root = contentRoot ?? Directory.GetCurrentDirectory();
                sqlite.DataSource = Path.GetFullPath(Path.Combine(root, sqlite.DataSource));
            }

            var directory = Path.GetDirectoryName(sqlite.DataSource);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var sqliteConnectionString = sqlite.ConnectionString;
            services.AddDbContext<DiAvtoDbContext>(
                options => options.UseSqlite(sqliteConnectionString),
                ServiceLifetime.Transient,
                ServiceLifetime.Transient);
        }

        services.AddHttpClient(CarPhotoDownloader.HttpClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(45);
            client.DefaultRequestHeaders.UserAgent.ParseAdd(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            client.DefaultRequestHeaders.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
        }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5
        });
        services.AddSingleton<CarPhotoDownloader>();

        // Transient: у каждого компонента/сервиса свой DbContext, чтобы параллельная загрузка
        // нескольких компонентов Blazor не запускала операции на одном экземпляре контекста.
        services.AddTransient<IShowcaseCarService, ShowcaseCarService>();
        services.AddTransient<IReviewService, ReviewService>();
        services.AddTransient<IOfficeService, OfficeService>();
        services.AddTransient<IFaqService, FaqService>();
        services.AddTransient<ISiteSettingsService, SiteSettingsService>();
        services.AddTransient<ILeadService, LeadService>();
        services.AddTransient<IContentSectionService, ContentSectionService>();
        services.AddTransient<IClientCardPublicService, ClientCardPublicService>();
        services.AddTransient<ICreditCalculatorSettingsService, CreditCalculatorSettingsService>();

        return services;
    }

    public static string ResolveDatabaseProvider(IConfiguration configuration, string? connectionString)
    {
        var configured = configuration["Database:Provider"]?.Trim();
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Equals(SqliteProvider, StringComparison.OrdinalIgnoreCase) ||
                   configured.Equals("Sqlite", StringComparison.OrdinalIgnoreCase)
                ? SqliteProvider
                : PostgresProvider;
        }

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString.Contains("Host=", StringComparison.OrdinalIgnoreCase) ||
                   connectionString.Contains("Server=", StringComparison.OrdinalIgnoreCase)
                ? PostgresProvider
                : SqliteProvider;
        }

        return PostgresProvider;
    }

    /// <summary>
    /// Подключает структурированное логирование Serilog: консоль, файл и Seq.
    /// Настройки: Seq:Url, Seq:ApiKey, Logging:FilePath.
    /// </summary>
    public static IServiceCollection AddDiAvtoLogging(
        this IServiceCollection services,
        IConfiguration configuration,
        string applicationName)
    {
        var seqUrl = configuration["Seq:Url"]?.Trim();
        var seqApiKey = configuration["Seq:ApiKey"]?.Trim();
        var filePath = configuration["Logging:FilePath"]?.Trim();
        if (string.IsNullOrWhiteSpace(filePath))
        {
            filePath = Path.Combine(AppContext.BaseDirectory, "logs", $"{applicationName.ToLowerInvariant()}-.log");
        }

        var logDirectory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(logDirectory))
        {
            try
            {
                Directory.CreateDirectory(logDirectory);
            }
            catch
            {
                // Если каталог недоступен, файловый sink сам сообщит об ошибке, приложение продолжит работу.
            }
        }

        return services.AddDiAvtoSerilog(applicationName, seqUrl, seqApiKey, filePath);
    }
}
