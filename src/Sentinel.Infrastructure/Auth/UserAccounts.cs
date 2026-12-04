using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Sentinel.Domain.Entities;
using Sentinel.Infrastructure.Persistence;

namespace Sentinel.Infrastructure.Auth;

/// <summary>Seeded users (FR-25). Passwords use ASP.NET Core Identity's PasswordHasher, without the Identity stack.</summary>
public sealed class UserAccounts(IDbContextFactory<SentinelDbContext> contexts)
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
}
