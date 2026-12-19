using DiAvto.ManagerSite.Data;
using DiAvto.Domain;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Audit;

public sealed class AuditService
{
    private readonly DiAvtoDbContext _db;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly AuthenticationStateProvider _authenticationStateProvider;
    private readonly ILogger<AuditService> _logger;

    public AuditService(
        DiAvtoDbContext db,
        IHttpContextAccessor httpContextAccessor,
        AuthenticationStateProvider authenticationStateProvider,
        ILogger<AuditService> logger)
    {
        _db = db;
        _httpContextAccessor = httpContextAccessor;
        _authenticationStateProvider = authenticationStateProvider;
        _logger = logger;
    }

    public Task LogAsync(string action, string? details = null, CancellationToken cancellationToken = default)
    {
        return LogInternalAsync(null, action, details, cancellationToken);
    }

    /// <summary>
    /// Записывает действие от имени явно указанного пользователя (например, при входе/выходе,
    /// когда HttpContext.User ещё не заполнен).
    /// </summary>
    public Task LogForUserAsync(string userName, string action, string? details = null, CancellationToken cancellationToken = default)
    {
        return LogInternalAsync(userName, action, details, cancellationToken);
    }

    private async Task LogInternalAsync(
        string? explicitUserName,
        string action,
        string? details,
        CancellationToken cancellationToken)
    {
        var context = await ResolveContextAsync(explicitUserName, cancellationToken);

        try
        {
            _db.AdminAuditLogs.Add(new AdminAuditLog
            {
                UserName = context.UserName,
                Action = action,
                Details = details,
                IpAddress = context.IpAddress,
                Path = context.Path
            });
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Не удалось записать действие в журнал: {Action}", action);
        }

        // Дублируем событие в Serilog/Seq со структурированными полями.
        _logger.LogInformation(
            "Audit {AuditAction} by {AuditUser} (IP {AuditIp}, path {AuditPath}): {AuditDetails}",
            action,
            context.UserName,
            context.IpAddress ?? "-",
            context.Path ?? "-",
            details ?? "-");
    }

    public async Task<List<AdminAuditLog>> GetRecentAsync(
        int take = 100,
        string? userName = null,
        string? action = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var source = _db.AdminAuditLogs.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(userName))
        {
            var term = userName.Trim().ToLower();
            source = source.Where(x => x.UserName.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(action))
        {
            var term = action.Trim().ToLower();
            source = source.Where(x => x.Action.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim().ToLower();
            source = source.Where(x =>
                (x.Details ?? "").ToLower().Contains(term) ||
                x.Action.ToLower().Contains(term) ||
                x.UserName.ToLower().Contains(term) ||
                (x.Path ?? "").ToLower().Contains(term) ||
                (x.IpAddress ?? "").ToLower().Contains(term));
        }

        return await source
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .Take(Math.Clamp(take, 1, 1000))
            .ToListAsync(cancellationToken);
    }

    private async Task<AuditContext> ResolveContextAsync(string? explicitUserName, CancellationToken cancellationToken)
    {
        var httpContext = _httpContextAccessor.HttpContext;

        var userName = explicitUserName;
        if (string.IsNullOrWhiteSpace(userName))
        {
            userName = httpContext?.User?.Identity?.Name;
        }

        if (string.IsNullOrWhiteSpace(userName))
        {
            try
            {
                var state = await _authenticationStateProvider.GetAuthenticationStateAsync();
                userName = state.User.Identity?.Name;
            }
            catch
            {
                // Вне Blazor-контура (или во время завершения запроса) имя пользователя может быть недоступно.
            }
        }

        string? ipAddress = null;
        var remoteIp = httpContext?.Connection.RemoteIpAddress;
        if (remoteIp is not null)
        {
            if (remoteIp.IsIPv4MappedToIPv6)
            {
                remoteIp = remoteIp.MapToIPv4();
            }

            ipAddress = remoteIp.ToString();
        }

        var path = httpContext?.Request.Path.Value;
        if (path is not null &&
            (path.StartsWith("/_blazor", StringComparison.OrdinalIgnoreCase) || path.Length == 0))
        {
            // В интерактивном Blazor-контуре HttpContext относится к SignalR-соединению, а не к странице.
            path = null;
        }
        else if (path is not null && path.Length > 500)
        {
            path = path[..500];
        }

        return new AuditContext(
            string.IsNullOrWhiteSpace(userName) ? "system" : userName.Trim(),
            ipAddress,
            path);
    }

    private sealed record AuditContext(string UserName, string? IpAddress, string? Path);
}
