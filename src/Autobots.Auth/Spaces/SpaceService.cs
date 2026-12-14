using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Auth.Spaces;

public sealed record SpaceDto(string Id, string Name, string Kind, string Role);

public sealed record MemberDto(string AccountId, string? Email, string Role);

internal sealed class SpaceService(AutobotsDbContext db)
{
    /// <summary>Adds the personal space of a new account. The caller saves.</summary>
    public void AddPersonalSpace(Account account)
    {
        var space = new Space { Name = string.IsNullOrWhiteSpace(account.Name) ? "Personal" : account.Name, IsDefault = true, CreatedByAccountId = account.Id };
        db.Spaces.Add(space);
        db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, AccountId = account.Id, Role = SpaceRoles.Owner });
    }

    public async Task<List<SpaceDto>> ListAsync(Guid accountId, CancellationToken ct)
    {
        var rows = await db.SpaceMembers
            .Where(m => m.AccountId == accountId)
            .Join(db.Spaces, m => m.SpaceId, s => s.Id, (m, s) => new { s.Id, s.Name, s.IsDefault, m.Role, s.CreatedAt })
            .OrderByDescending(r => r.IsDefault).ThenBy(r => r.CreatedAt)
            .ToListAsync(ct);
        return rows.Select(r => new SpaceDto(r.Id.ToString(), r.Name, r.IsDefault ? SpaceRoles.PersonalKind : SpaceRoles.TeamKind, r.Role)).ToList();
    }

    public async Task<SpaceDto> CreateAsync(Guid accountId, string? name, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidRequestException("A space needs a name.");
        }

        var space = new Space { Name = name.Trim(), CreatedByAccountId = accountId };
        db.Spaces.Add(space);
        db.SpaceMembers.Add(new SpaceMember { SpaceId = space.Id, AccountId = accountId, Role = SpaceRoles.Owner });
        await db.SaveChangesAsync(ct);
        return new SpaceDto(space.Id.ToString(), space.Name, SpaceRoles.TeamKind, SpaceRoles.Owner);
    }

    public async Task<MemberDto> InviteAsync(Guid spaceId, Guid actorId, string? email, string? role, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new InvalidRequestException("An email is required.");
        }

        var newRole = ValidateRole(role);
        await EnsureTeamSpaceAsync(spaceId, ct);
        await EnsureCanGrantAsync(spaceId, actorId, newRole, ct);

        var normalized = email.Trim().ToUpperInvariant();
        var invitee = await db.Users.FirstOrDefaultAsync(a => a.NormalizedEmail == normalized, ct)
            ?? throw new NotFoundException("No account has this email.");
        if (await db.SpaceMembers.AnyAsync(m => m.SpaceId == spaceId && m.AccountId == invitee.Id, ct))
        {
            throw new ConflictException("This account is already a member.");
        }

        db.SpaceMembers.Add(new SpaceMember { SpaceId = spaceId, AccountId = invitee.Id, Role = newRole });
        await db.SaveChangesAsync(ct);
        return new MemberDto(invitee.Id.ToString(), invitee.Email, newRole);
    }

    public async Task<MemberDto> ChangeRoleAsync(Guid spaceId, Guid actorId, Guid targetId, string? role, CancellationToken ct)
    {
        var newRole = ValidateRole(role);
        var target = await FindMemberAsync(spaceId, targetId, ct);
        await EnsureCanGrantAsync(spaceId, actorId, newRole, ct);
        await EnsureCanManageAsync(spaceId, actorId, target, ct);
        if (target.Role == SpaceRoles.Owner && newRole != SpaceRoles.Owner)
        {
            await EnsureAnotherOwnerAsync(spaceId, ct);
        }

        target.Role = newRole;
        await db.SaveChangesAsync(ct);
        var email = await db.Users.Where(a => a.Id == targetId).Select(a => a.Email).FirstOrDefaultAsync(ct);
        return new MemberDto(targetId.ToString(), email, newRole);
    }

    public async Task RemoveAsync(Guid spaceId, Guid actorId, Guid targetId, CancellationToken ct)
    {
        var target = await FindMemberAsync(spaceId, targetId, ct);
        await EnsureTeamSpaceAsync(spaceId, ct);
        // Every member can leave. Only an admin or owner removes another member.
        if (actorId != targetId)
        {
            await EnsureCanManageAsync(spaceId, actorId, target, ct);
        }

        if (target.Role == SpaceRoles.Owner)
        {
            await EnsureAnotherOwnerAsync(spaceId, ct);
        }

        db.SpaceMembers.Remove(target);
        await db.SaveChangesAsync(ct);
    }

    private static string ValidateRole(string? role)
    {
        var normalized = role?.Trim().ToLowerInvariant();
        return SpaceRoles.IsValid(normalized) ? normalized! : throw new InvalidRequestException("The role must be owner, admin or member.");
    }

    private async Task<SpaceMember> FindMemberAsync(Guid spaceId, Guid accountId, CancellationToken ct) =>
        await db.SpaceMembers.FirstOrDefaultAsync(m => m.SpaceId == spaceId && m.AccountId == accountId, ct)
        ?? throw new NotFoundException("This account is not a member of the space.");

    private async Task EnsureTeamSpaceAsync(Guid spaceId, CancellationToken ct)
    {
        if (await db.Spaces.AnyAsync(s => s.Id == spaceId && s.IsDefault, ct))
        {
            throw new ConflictException("A personal space has one member.");
        }
    }

    private async Task<int> ActorRankAsync(Guid spaceId, Guid actorId, CancellationToken ct) =>
        SpaceRoles.Rank(await db.SpaceMembers.Where(m => m.SpaceId == spaceId && m.AccountId == actorId).Select(m => m.Role).FirstOrDefaultAsync(ct));

    /// <summary>An admin grants member or admin. Only an owner grants owner.</summary>
    private async Task EnsureCanGrantAsync(Guid spaceId, Guid actorId, string role, CancellationToken ct)
    {
        var rank = await ActorRankAsync(spaceId, actorId, ct);
        if (rank < SpaceRoles.Rank(SpaceRoles.Admin) || SpaceRoles.Rank(role) > rank)
        {
            throw new ForbiddenException("Your role cannot grant this role.");
        }
    }

    /// <summary>An actor manages a member of equal or lower rank, and only as an admin or owner.</summary>
    private async Task EnsureCanManageAsync(Guid spaceId, Guid actorId, SpaceMember target, CancellationToken ct)
    {
        var rank = await ActorRankAsync(spaceId, actorId, ct);
        if (rank < SpaceRoles.Rank(SpaceRoles.Admin) || SpaceRoles.Rank(target.Role) > rank)
        {
            throw new ForbiddenException("Your role cannot manage this member.");
        }
    }

    private async Task EnsureAnotherOwnerAsync(Guid spaceId, CancellationToken ct)
    {
        if (await db.SpaceMembers.CountAsync(m => m.SpaceId == spaceId && m.Role == SpaceRoles.Owner, ct) < 2)
        {
            throw new ConflictException("A space needs at least one owner.");
        }
    }
}
