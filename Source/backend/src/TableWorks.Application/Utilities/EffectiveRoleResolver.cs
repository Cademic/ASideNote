using Microsoft.Extensions.Configuration;

namespace ASideNote.Application.Utilities;

/// <summary>
/// Single source of truth for the role placed in access tokens and shown in the profile.
/// Emails listed in Admin:AllowedEmails are promoted to Admin, but only when the account's
/// email is verified (so changing to an admin's address can't grant Admin before verification).
/// </summary>
public static class EffectiveRoleResolver
{
    public const string AdminRole = "Admin";

    public static string GetEffectiveRole(IConfiguration configuration, string email, bool isEmailVerified, string dbRole)
    {
        if (!isEmailVerified)
            return dbRole;

        var allowedEmails = configuration.GetSection("Admin:AllowedEmails").Get<string[]>() ?? [];
        var adminEmails = new HashSet<string>(allowedEmails, StringComparer.OrdinalIgnoreCase);
        return adminEmails.Contains(email) ? AdminRole : dbRole;
    }
}
