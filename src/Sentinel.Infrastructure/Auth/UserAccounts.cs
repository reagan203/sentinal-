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
    public async Task<User?> RegisterAsync(string name, string email, string password, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var normalised = email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == normalised, ct))
        {
            return null;
        }

        var user = new User { Id = Guid.NewGuid(), Name = name.Trim(), Email = normalised, Role = UserRole.Viewer, CreatedAt = clock.UtcNow };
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

    /// <summary>False when the current password is wrong or the user is gone.</summary>
    public async Task<bool> ChangePasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);
        if (user is null || Hasher.VerifyHashedPassword(user, user.PasswordHash, currentPassword) == PasswordVerificationResult.Failed)
        {
            return false;
        }

        user.PasswordHash = Hasher.HashPassword(user, newPassword);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<Paged<User>> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        await using var db = await contexts.CreateDbContextAsync(ct);
        var total = await db.Users.LongCountAsync(ct);
        var items = await db.Users.AsNoTracking().OrderBy(u => u.Name).ThenBy(u => u.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new(items, page, pageSize, total);
    }

    /// <summary>
    /// Sets another user's role. Nobody changes their own, so the caller always remains as an Approver; role changes
    /// are serialised and the caller is checked again inside the transaction, so two Approvers demoting each other at
    /// the same time cannot leave the system without one.
    /// </summary>
    public async Task<User> SetRoleAsync(Guid callerId, Guid userId, UserRole role, CancellationToken ct)
    {
        if (callerId == userId)
        {
            throw new InvalidStateException("You cannot change your own role; ask another Approver.", null);
        }

        await using var db = await contexts.CreateDbContextAsync(ct);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(hashtext('sentinel:user-roles'))", token);
            if (!await db.Users.AnyAsync(u => u.Id == callerId && u.Role == UserRole.Approver, token))
            {
                throw new InvalidStateException("You are no longer an Approver.", null);
            }

            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId, token) ?? throw new NotFoundException("User", userId);
            user.Role = role;
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return user;
        }, ct);
    }
}
