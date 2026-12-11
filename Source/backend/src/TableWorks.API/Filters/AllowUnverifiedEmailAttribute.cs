namespace ASideNote.API.Filters;

/// <summary>
/// Exempts an [Authorize] action or controller from the global RequireVerifiedEmailFilter, so a
/// signed-in user whose email is not yet verified can still call it (e.g. logout, GET users/me, delete account).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = true)]
public sealed class AllowUnverifiedEmailAttribute : Attribute
{
}
