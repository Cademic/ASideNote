namespace ASideNote.Application.Interfaces;

/// <summary>Lets Application services recognise provider-specific database errors without referencing the provider.</summary>
public interface IDbExceptionClassifier
{
    /// <summary>
    /// True if the exception (or an inner exception) is a unique-constraint violation (PostgreSQL 23505).
    /// When constraintNameFragment is given, the violated constraint/index name must contain it (case-insensitive).
    /// </summary>
    bool IsUniqueViolation(Exception exception, string? constraintNameFragment = null);
}
