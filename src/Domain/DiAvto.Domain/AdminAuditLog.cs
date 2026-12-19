namespace DiAvto.Domain;

public class AdminAuditLog
{
    public int Id { get; set; }

    public string UserName { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public string? Details { get; set; }

    /// <summary>IP-адрес запроса, если действие выполнялось в рамках HTTP-запроса.</summary>
    public string? IpAddress { get; set; }

    /// <summary>HTTP-путь запроса (например, /admin/cards или /cars/1/photos.zip).</summary>
    public string? Path { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
