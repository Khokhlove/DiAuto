using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace DiAvto.Infrastructure;

public sealed class DiAvtoDbContextFactory : IDesignTimeDbContextFactory<DiAvtoDbContext>
{
    public DiAvtoDbContext CreateDbContext(string[] args)
    {
        // Используется только при генерации миграций PostgreSQL (dotnet ef).
        var connectionString =
            Environment.GetEnvironmentVariable("DIAVTO_MIGRATIONS_CONNECTION")
            ?? "Host=127.0.0.1;Port=5432;Database=diavto;Username=diavto;Password=diavto";

        var options = new DbContextOptionsBuilder<DiAvtoDbContext>()
            .UseNpgsql(connectionString)
            .Options;

        return new DiAvtoDbContext(options);
    }
}
