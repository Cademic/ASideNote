using Npgsql;
using ASideNote.Application.Interfaces;

namespace ASideNote.Infrastructure.Services;

public sealed class PostgresDbExceptionClassifier : IDbExceptionClassifier
{
    public bool IsUniqueViolation(Exception exception, string? constraintNameFragment = null)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is PostgresException pg && pg.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return constraintNameFragment is null
                    || (pg.ConstraintName?.Contains(constraintNameFragment, StringComparison.OrdinalIgnoreCase) ?? false);
            }
        }
        return false;
    }
}
