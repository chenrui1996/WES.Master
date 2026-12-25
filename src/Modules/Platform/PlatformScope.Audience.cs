using Microsoft.EntityFrameworkCore;
using Wes.Platform.Domain;
using Wes.Platform.Features.Authorization;
using Wes.Platform.Features.Tenancy;

namespace Wes.Platform;

/// <summary>Minimal current directory facts for trusted owner-to-owner audience evaluation, not a client directory export.</summary>
public sealed record DirectoryRecipient(bool Eligible, Guid DepartmentId, Guid[] RoleIds);

public sealed partial class PlatformScope
{
    /// <summary>Returns current session-eligible recipient facts. No caller-supplied role or department claims are used.</summary>
    public async Task<DirectoryRecipient> ReadDirectoryRecipientAsync(TenantContext context, CancellationToken ct = default)
    {
        var grants = await new CurrentAuthorization(_database, _clock).ReadGrantsAsync(context, ct);
        if (grants.IsEmpty) return new(false, Guid.Empty, []);
        var department = await _database.DirectoryUsers.AsNoTracking().Where(user => user.Id == context.ActorId)
            .Select(user => user.DepartmentId).SingleAsync(ct);
        var roles = await (from membership in _database.Memberships.AsNoTracking()
                           join role in _database.Roles.AsNoTracking()
                               on new { membership.TenantId, Id = membership.RoleId } equals new { role.TenantId, role.Id }
                           where membership.UserId == context.ActorId && role.Enabled
                           select role.Id).Distinct().ToArrayAsync(ct);
        return new(true, department, roles);
    }

    /// <summary>Validates bounded explicit selectors and nonempty live intersection inside the directory owner.</summary>
    public async Task<bool> IsDirectoryAudienceValidAsync(TenantContext context, Guid[] departments, Guid[] users, Guid[] roles,
        CancellationToken ct = default)
    {
        if (!Valid(departments) || !Valid(users) || !Valid(roles) || departments.Length == 0 || users.Length + roles.Length == 0)
            return false;
        if ((await new CurrentAuthorization(_database, _clock).ReadGrantsAsync(context, ct)).IsEmpty) return false;
        var selectedDepartments = _database.Departments.AsNoTracking().Where(ScopeExpressions.MatchIds<DirectoryDepartment>(row => row.Id, departments));
        var selectedRoles = _database.Roles.AsNoTracking().Where(ScopeExpressions.MatchIds<AccessRole>(row => row.Id, roles));
        if (await selectedDepartments.CountAsync(row => row.Enabled, ct) != departments.Length ||
            await selectedRoles.CountAsync(row => row.Enabled, ct) != roles.Length)
            return false;
        var eligible = from user in _database.DirectoryUsers.AsNoTracking()
                       join department in _database.Departments.AsNoTracking()
                           on new { user.TenantId, Id = user.DepartmentId } equals new { department.TenantId, department.Id }
                       join tenant in _database.DirectoryTenants.AsNoTracking() on user.TenantId equals tenant.TenantId
                       where user.Enabled && department.Enabled && tenant.Enabled &&
                           !_database.PasswordCredentials.Any(credential => credential.UserId == user.Id && !credential.Enabled)
                       select user;
        if (await eligible.Where(ScopeExpressions.MatchIds<DirectoryUser>(user => user.Id, users)).CountAsync(ct) != users.Length) return false;
        var selectedMembers = from membership in _database.Memberships.AsNoTracking()
                              join role in selectedRoles
                                  on new { membership.TenantId, Id = membership.RoleId } equals new { role.TenantId, role.Id }
                              where role.Enabled
                              select membership.UserId;
        var selectedUsers = eligible.Where(ScopeExpressions.MatchIds<DirectoryUser>(user => user.Id, users));
        return await eligible.Where(ScopeExpressions.MatchIds<DirectoryUser>(user => user.DepartmentId, departments))
            .AnyAsync(user => selectedUsers.Any(selected => selected.Id == user.Id) || selectedMembers.Contains(user.Id), ct);

        static bool Valid(Guid[]? ids) => ids is { Length: <= 100 } && ids.All(id => id != Guid.Empty) &&
            ids.Distinct().Count() == ids.Length;
    }
}
