using System.Security.Claims;
using DiAvto.Application.Access;
using DiAvto.ManagerSite.Data;
using DiAvto.ManagerSite.Features.Audit;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Access;

public sealed record RoleInfo(
    string Id,
    string Name,
    string Description,
    bool IsAdmin,
    bool IsSystem,
    List<string> PageKeys);

public sealed class AccessService
{
    private static readonly HashSet<string> KnownPages =
        AdminPageAccess.Pages.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);

    private readonly RoleManager<IdentityRole> _roleManager;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly AuditService _audit;

    public AccessService(
        RoleManager<IdentityRole> roleManager,
        UserManager<ApplicationUser> userManager,
        AuditService audit)
    {
        _roleManager = roleManager;
        _userManager = userManager;
        _audit = audit;
    }

    public async Task<List<RoleInfo>> GetRolesAsync()
    {
        var roles = await _roleManager.Roles.AsNoTracking().ToListAsync();
        var result = new List<RoleInfo>();

        foreach (var role in roles)
        {
            var name = role.Name ?? "";
            var isAdmin = string.Equals(name, AdminPageAccess.AdminRole, StringComparison.Ordinal);
            var isSystem = isAdmin || string.Equals(name, AdminPageAccess.ManagerRole, StringComparison.Ordinal);
            var claims = await _roleManager.GetClaimsAsync(role);
            var pages = isAdmin
                ? AdminPageAccess.Pages.Select(x => x.Key).ToList()
                : claims
                    .Where(x => x.Type == AdminPageAccess.ClaimType && KnownPages.Contains(x.Value))
                    .Select(x => x.Value)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
            var description = claims
                .FirstOrDefault(x => x.Type == AdminPageAccess.RoleDescriptionClaimType)?.Value
                ?? DefaultDescription(name);

            result.Add(new RoleInfo(role.Id, name, description, isAdmin, isSystem, pages));
        }

        return result
            .OrderByDescending(x => x.Name == AdminPageAccess.AdminRole)
            .ThenByDescending(x => x.Name == AdminPageAccess.ManagerRole)
            .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<Dictionary<string, int>> GetRoleUserCountsAsync()
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in await _roleManager.Roles.AsNoTracking().ToListAsync())
        {
            var name = role.Name ?? "";
            counts[name] = (await _userManager.GetUsersInRoleAsync(name)).Count;
        }

        return counts;
    }

    public async Task<Dictionary<string, List<string>>> GetRolePagesMapAsync()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in await _roleManager.Roles.AsNoTracking().ToListAsync())
        {
            var name = role.Name ?? "";
            if (string.Equals(name, AdminPageAccess.AdminRole, StringComparison.Ordinal))
            {
                map[name] = AdminPageAccess.Pages.Select(x => x.Key).ToList();
                continue;
            }

            var claims = await _roleManager.GetClaimsAsync(role);
            map[name] = claims
                .Where(x => x.Type == AdminPageAccess.ClaimType && KnownPages.Contains(x.Value))
                .Select(x => x.Value)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        return map;
    }

    public async Task<List<string>> GetUserDirectPagesAsync(ApplicationUser user)
    {
        var claims = await _userManager.GetClaimsAsync(user);
        return claims
            .Where(x => x.Type == AdminPageAccess.ClaimType && KnownPages.Contains(x.Value))
            .Select(x => x.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public async Task<(bool Ok, string? Error)> CreateRoleAsync(
        string name,
        string? description,
        IEnumerable<string> pageKeys)
    {
        var roleName = name.Trim();
        if (string.IsNullOrWhiteSpace(roleName))
        {
            return (false, "Укажите название роли.");
        }

        if (await _roleManager.RoleExistsAsync(roleName))
        {
            return (false, $"Роль «{roleName}» уже существует.");
        }

        var role = new IdentityRole(roleName);
        var create = await _roleManager.CreateAsync(role);
        if (!create.Succeeded)
        {
            return (false, string.Join("; ", create.Errors.Select(x => x.Description)));
        }

        var pages = NormalizePages(pageKeys);
        foreach (var page in pages)
        {
            await _roleManager.AddClaimAsync(role, new Claim(AdminPageAccess.ClaimType, page));
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            await _roleManager.AddClaimAsync(
                role,
                new Claim(AdminPageAccess.RoleDescriptionClaimType, description.Trim()));
        }

        await _audit.LogAsync("role.create", $"Создана роль «{roleName}»: разделов — {pages.Count}.");
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> UpdateRoleAsync(
        string roleId,
        string? description,
        IEnumerable<string> pageKeys)
    {
        var role = await _roleManager.FindByIdAsync(roleId);
        if (role is null)
        {
            return (false, "Роль не найдена.");
        }

        var roleName = role.Name ?? "";
        if (string.Equals(roleName, AdminPageAccess.AdminRole, StringComparison.Ordinal))
        {
            return (false, "Роль «Администратор» всегда имеет полный доступ и не редактируется.");
        }

        var desiredPages = NormalizePages(pageKeys);
        var claims = await _roleManager.GetClaimsAsync(role);

        var currentPages = claims
            .Where(x => x.Type == AdminPageAccess.ClaimType)
            .Select(x => x.Value)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var page in desiredPages.Except(currentPages))
        {
            var result = await _roleManager.AddClaimAsync(role, new Claim(AdminPageAccess.ClaimType, page));
            if (!result.Succeeded)
            {
                return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
            }
        }

        foreach (var page in currentPages.Except(desiredPages))
        {
            var claim = claims.FirstOrDefault(x => x.Type == AdminPageAccess.ClaimType && x.Value == page);
            if (claim is not null)
            {
                await _roleManager.RemoveClaimAsync(role, claim);
            }
        }

        var descriptionClaims = claims
            .Where(x => x.Type == AdminPageAccess.RoleDescriptionClaimType)
            .ToList();
        foreach (var old in descriptionClaims)
        {
            await _roleManager.RemoveClaimAsync(role, old);
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            await _roleManager.AddClaimAsync(
                role,
                new Claim(AdminPageAccess.RoleDescriptionClaimType, description.Trim()));
        }

        await TouchUsersInRoleAsync(roleName);
        await _audit.LogAsync(
            "role.update",
            $"Роль «{roleName}» обновлена: разделов — {desiredPages.Count} ({string.Join(", ", desiredPages)}).");
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteRoleAsync(string roleId)
    {
        var role = await _roleManager.FindByIdAsync(roleId);
        if (role is null)
        {
            return (false, "Роль не найдена.");
        }

        var roleName = role.Name ?? "";
        if (string.Equals(roleName, AdminPageAccess.AdminRole, StringComparison.Ordinal) ||
            string.Equals(roleName, AdminPageAccess.ManagerRole, StringComparison.Ordinal))
        {
            return (false, "Системную роль удалить нельзя. Можно изменить её права.");
        }

        var users = await _userManager.GetUsersInRoleAsync(roleName);
        if (users.Count > 0)
        {
            return (false, $"Роль назначена пользователям ({users.Count}). Сначала снимите её у них.");
        }

        var claims = await _roleManager.GetClaimsAsync(role);
        foreach (var claim in claims)
        {
            await _roleManager.RemoveClaimAsync(role, claim);
        }

        var delete = await _roleManager.DeleteAsync(role);
        if (!delete.Succeeded)
        {
            return (false, string.Join("; ", delete.Errors.Select(x => x.Description)));
        }

        await _audit.LogAsync("role.delete", $"Роль «{roleName}» удалена.");
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> SetUserRolesAsync(
        ApplicationUser user,
        IEnumerable<string> desiredRoleNames,
        int adminCount)
    {
        var allRoles = await _roleManager.Roles.AsNoTracking().ToListAsync();
        var canonical = allRoles
            .Where(x => !string.IsNullOrWhiteSpace(x.Name))
            .ToDictionary(x => x.Name!, x => x.Name!, StringComparer.OrdinalIgnoreCase);

        var desired = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in desiredRoleNames)
        {
            if (!canonical.TryGetValue(name, out var actual))
            {
                return (false, $"Роль «{name}» не найдена.");
            }

            desired.Add(actual);
        }

        var current = (await _userManager.GetRolesAsync(user)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (current.Contains(AdminPageAccess.AdminRole) && !desired.Contains(AdminPageAccess.AdminRole) && adminCount <= 1)
        {
            return (false, "Нельзя снять роль администратора с последнего администратора.");
        }

        var changed = false;
        foreach (var role in desired.Except(current))
        {
            var result = await _userManager.AddToRoleAsync(user, role);
            if (!result.Succeeded)
            {
                return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
            }

            changed = true;
            await _audit.LogAsync("user.role.grant", $"{user.Email}: выдана роль «{role}».");
        }

        foreach (var role in current.Except(desired))
        {
            var result = await _userManager.RemoveFromRoleAsync(user, role);
            if (!result.Succeeded)
            {
                return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
            }

            changed = true;
            await _audit.LogAsync("user.role.revoke", $"{user.Email}: снята роль «{role}».");
        }

        if (changed)
        {
            await _userManager.UpdateSecurityStampAsync(user);
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> SetUserPageAsync(ApplicationUser user, string pageKey, bool granted)
    {
        if (!KnownPages.Contains(pageKey))
        {
            return (false, "Неизвестный раздел.");
        }

        var claims = await _userManager.GetClaimsAsync(user);
        var existing = claims.FirstOrDefault(x => x.Type == AdminPageAccess.ClaimType && x.Value == pageKey);
        var title = AdminPageAccess.Title(pageKey);

        if (granted && existing is null)
        {
            var result = await _userManager.AddClaimAsync(user, new Claim(AdminPageAccess.ClaimType, pageKey));
            if (!result.Succeeded)
            {
                return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
            }

            await _userManager.UpdateSecurityStampAsync(user);
            await _audit.LogAsync("user.page.grant", $"{user.Email}: выдано личное право на «{title}» ({pageKey}).");
        }
        else if (!granted && existing is not null)
        {
            var result = await _userManager.RemoveClaimAsync(user, existing);
            if (!result.Succeeded)
            {
                return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
            }

            await _userManager.UpdateSecurityStampAsync(user);
            await _audit.LogAsync("user.page.revoke", $"{user.Email}: снято личное право на «{title}» ({pageKey}).");
        }

        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> SetUserLockedAsync(ApplicationUser user, bool locked)
    {
        user.LockoutEnabled = true;
        user.LockoutEnd = locked ? DateTimeOffset.UtcNow.AddYears(100) : null;
        var result = await _userManager.UpdateAsync(user);
        if (!result.Succeeded)
        {
            return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
        }

        await _userManager.UpdateSecurityStampAsync(user);
        await _audit.LogAsync(locked ? "user.block" : "user.unblock", $"{user.Email}: доступ {(locked ? "заблокирован" : "разблокирован")}.");
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> ResetPasswordAsync(ApplicationUser user, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
        {
            return (false, "Укажите новый пароль.");
        }

        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var result = await _userManager.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
        {
            return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
        }

        await _userManager.UpdateSecurityStampAsync(user);
        await _audit.LogAsync("user.password.reset", $"{user.Email}: пароль изменён администратором.");
        return (true, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteUserAsync(ApplicationUser user, int adminCount)
    {
        var isAdmin = await _userManager.IsInRoleAsync(user, AdminPageAccess.AdminRole);
        if (isAdmin && adminCount <= 1)
        {
            return (false, "Нельзя удалить последнего администратора.");
        }

        var email = user.Email ?? user.UserName ?? user.Id;
        var result = await _userManager.DeleteAsync(user);
        if (!result.Succeeded)
        {
            return (false, string.Join("; ", result.Errors.Select(x => x.Description)));
        }

        await _audit.LogAsync("user.delete", $"Пользователь {email} удалён.");
        return (true, null);
    }

    private async Task TouchUsersInRoleAsync(string roleName)
    {
        var users = await _userManager.GetUsersInRoleAsync(roleName);
        foreach (var user in users)
        {
            await _userManager.UpdateSecurityStampAsync(user);
        }
    }

    private static List<string> NormalizePages(IEnumerable<string> pageKeys)
    {
        return pageKeys
            .Where(x => KnownPages.Contains(x))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => IndexOfPage(x))
            .ToList();
    }

    private static int IndexOfPage(string pageKey)
    {
        for (var i = 0; i < AdminPageAccess.Pages.Count; i++)
        {
            if (AdminPageAccess.Pages[i].Key == pageKey)
            {
                return i;
            }
        }

        return int.MaxValue;
    }

    private static string DefaultDescription(string roleName)
    {
        return roleName switch
        {
            AdminPageAccess.AdminRole => "Полный доступ ко всем разделам (системная роль).",
            AdminPageAccess.ManagerRole => "Базовый доступ менеджера: дашборд, поиски, автомобили.",
            _ => ""
        };
    }
}
