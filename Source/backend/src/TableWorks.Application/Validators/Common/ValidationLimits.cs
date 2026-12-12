namespace ASideNote.Application.Validators.Common;

/// <summary>Shared bounds for ID lists and free-text filters in request DTOs.</summary>
public static class ValidationLimits
{
    /// <summary>Max note IDs per bulk request.</summary>
    public const int MaxBulkIds = 100;

    public const int MaxSearchLength = 200;
    public const int MaxSortFieldLength = 32;

    public static bool IsValidSortOrder(string? s) => s is null || s is "asc" or "desc";
}
