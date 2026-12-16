using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Sentinel.Contracts;
using Sentinel.Domain;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;
using Sentinel.Infrastructure.Persistence.Queries;
using Sentinel.Infrastructure.Remediations;

namespace Sentinel.Infrastructure.Auth;

/// <summary>Seeded and self-registered users (FR-25, PL-22). Passwords use ASP.NET Core Identity's PasswordHasher, without the Identity stack.</summary>
public sealed class UserAccounts(IDbContextFactory<SentinelDbContext> contexts, IClock clock)
{
    private static readonly PasswordHasher<User> Hasher = new();

    // Verified when the email is unknown, so a miss costs the same time as a wrong password.
    private static readonly string DummyHash = Hasher.HashPassword(new User(), "not-a-real-password-" + Guid.NewGuid());

    public static string Hash(User user, string password) => Hasher.HashPassword(user, password);

    /// <summary>Returns the user when the credentials are valid, otherwise null. Never says which part was wrong.</summary>
    public async Task<User?> VerifyAsync(string email, string password, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var normalised = email.Trim().ToLowerInvariant();
        var user = await db.Users.SingleOrDefaultAsync(u => u.Email == normalised, ct);
        if (user is null)
        {
            Hasher.VerifyHashedPassword(new User(), DummyHash, password);
            return null;
        }

        var result = Hasher.VerifyHashedPassword(user, user.PasswordHash, password);
        if (result == PasswordVerificationResult.Failed)
        {
            return null;
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = Hasher.HashPassword(user, password);
            await db.SaveChangesAsync(ct);
        }

        return user;
    }

    public async Task<User?> GetAsync(Guid id, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == id, ct);
    }

    /// <summary>Creates a Viewer. Null when the e-mail already has an account (also when two sign-ups race).</summary>
    public Task<User?> RegisterAsync(string name, string email, string password, CancellationToken ct) =>
        AddAsync(name, email, password, UserRole.Viewer, temporary: false, ct);

    /// <summary>An Approver adds someone: the account works with a one-time password that must be replaced. Null when the e-mail is taken.</summary>
    public async Task<(User User, string TemporaryPassword)?> CreateAsync(string name, string email, UserRole role, CancellationToken ct)
    {
        var password = NewTemporaryPassword();
        return await AddAsync(name, email, password, role, temporary: true, ct) is { } user ? (user, password) : null;
    }

    private async Task<User?> AddAsync(string name, string email, string password, UserRole role, bool temporary, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var normalised = email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == normalised, ct))
        {
            return null;
        }

        var user = new User { Id = Guid.NewGuid(), Name = name.Trim(), Email = normalised, Role = role, MustChangePassword = temporary, CreatedAt = clock.UtcNow };
        user.PasswordHash = Hasher.HashPassword(user, password);
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
            return user;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return null;
        }
    }

    /// <summary>The user with a new password and a new token version (every other session ends); null when the current password is wrong or the user is gone.</summary>
    public async Task<User?> ChangePasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || Hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            return null;
        }

        user.PasswordHash = Hasher.HashPassword(user, newPassword);
        user.MustChangePassword = false;
        user.TokenVersion++;
        await db.SaveChangesAsync(ct);
        return user;
    }

    public async Task<Paged<User>> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var total = await db.Users.LongCountAsync(ct);
        var items = await db.Users.AsNoTracking().OrderBy(u => u.Name).ThenBy(u => u.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    /// <summary>Changes another user's role or turns their account off or on. A real change ends their sessions.</summary>
    public Task<User> UpdateAsync(Guid callerId, Guid userId, UserRole? role, bool? disabled, CancellationToken ct) =>
        ManageAsync(callerId, userId, "You cannot change your own role or access; ask another Approver.", user =>
        {
            if ((role is null || role == user.Role) && (disabled is null || disabled == user.DisabledAt is not null))
            {
                return;
            }

            user.Role = role ?? user.Role;
            user.DisabledAt = disabled switch { true => user.DisabledAt ?? clock.UtcNow, false => null, null => user.DisabledAt };
            user.TokenVersion++;
        }, ct);

    /// <summary>For a forgotten password: a one-time password that must be replaced at the next sign-in. Ends the user's sessions.</summary>
    public async Task<(User User, string TemporaryPassword)> ResetPasswordAsync(Guid callerId, Guid userId, CancellationToken ct)
    {
        var password = NewTemporaryPassword();
        var user = await ManageAsync(callerId, userId, "Change your own password under Account instead of resetting it.", u =>
        {
            u.PasswordHash = Hasher.HashPassword(u, password);
            u.MustChangePassword = true;
            u.TokenVersion++;
        }, ct);
        return (user, password);
    }

    /// <summary>Letters and digits without the look-alikes (0/O, 1/l/I), about 93 bits.</summary>
    private static string NewTemporaryPassword() =>
        RandomNumberGenerator.GetString("ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789", 16);

    /// <summary>
    /// Changes another user. Nobody changes themselves here, so the caller always remains as an Approver; changes are
    /// serialised and the caller is checked again inside the transaction, so two Approvers demoting or disabling each
    /// other at the same time cannot leave the system without one.
    /// </summary>
    private async Task<User> ManageAsync(Guid callerId, Guid userId, string selfMessage, Action<User> change, CancellationToken ct)
    {
        if (callerId == userId)
        {
            throw new InvalidStateException(selfMessage, null);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('sentinel:user-roles'))", token);
            if (!await db.Users.AnyAsync(u => u.Id == callerId && u.Role == UserRole.Approver && u.DisabledAt == null, token))
            {
                throw new InvalidStateException("You are no longer an Approver.", null);
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, token) ?? throw new NotFoundException("User", userId);
            change(user);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return user;
        }, ct);
    }
}
