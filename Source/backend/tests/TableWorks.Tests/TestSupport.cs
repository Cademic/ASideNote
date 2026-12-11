using Microsoft.EntityFrameworkCore;
using ASideNote.Core.Entities;
using ASideNote.Infrastructure.Data;

namespace ASideNote.Tests;

internal static class TestSupport
{
    public static AppDbContext NewDb()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new AppDbContext(options);
    }

    /// <summary>Most entities carry a global query filter that requires the owning User row to exist.</summary>
    public static User NewUser(string? email = null, string? passwordHash = "hash", bool verified = true)
    {
        var id = Guid.NewGuid();
        return new User
        {
            Id = id,
            Username = $"user-{id:N}",
            Email = email ?? $"{id:N}@example.com",
            PasswordHash = passwordHash ?? string.Empty,
            Role = "User",
            IsActive = true,
            IsEmailVerified = verified,
            CreatedAt = DateTime.UtcNow
        };
    }
}
