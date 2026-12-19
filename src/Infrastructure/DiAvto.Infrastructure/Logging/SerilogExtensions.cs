using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;

namespace DiAvto.Infrastructure.Logging;

public static class SerilogExtensions
{
    public static IServiceCollection AddDiAvtoSerilog(
        this IServiceCollection services,
        string applicationName,
        string? seqUrl,
        string? seqApiKey,
        string? filePath)
    {
        services.AddSerilog((_, loggerConfiguration) =>
        {
            loggerConfiguration
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
                .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", LogEventLevel.Warning)
                .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
                .Enrich.FromLogContext()
                .Enrich.WithProperty("Application", applicationName)
                .Enrich.WithProperty("Instance", Environment.MachineName)
                .WriteTo.Console(
                    outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Application} {SourceContext}: {Message:lj}{NewLine}{Exception}");

            if (!string.IsNullOrWhiteSpace(filePath))
            {
                loggerConfiguration.WriteTo.File(
                    filePath,
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 14,
                    fileSizeLimitBytes: 50 * 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    shared: false,
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Application} [{SourceContext}] {Message:lj}{NewLine}{Exception}");
            }

            if (!string.IsNullOrWhiteSpace(seqUrl))
            {
                loggerConfiguration.WriteTo.Seq(
                    seqUrl,
                    apiKey: string.IsNullOrWhiteSpace(seqApiKey) ? null : seqApiKey,
                    batchPostingLimit: 200,
                    period: TimeSpan.FromSeconds(2));
            }
        });

        return services;
    }
}
