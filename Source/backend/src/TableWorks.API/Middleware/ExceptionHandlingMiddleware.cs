using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Npgsql;
using ASideNote.Application.Common.Exceptions;

namespace ASideNote.API.Middleware;

public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;
    private readonly IWebHostEnvironment _env;

    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger,
        IWebHostEnvironment env)
    {
        _next = next;
        _logger = logger;
        _env = env;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception exception) when (context.Response.HasStarted)
        {
            // Headers/body already sent: we cannot write an error payload. Log and let the server abort the response.
            _logger.LogError(exception, "Unhandled exception after the response had started; the response cannot be rewritten.");
            throw;
        }
        catch (ForbiddenException exception)
        {
            _logger.LogWarning("Forbidden ({Code}): {Message}", exception.Code, exception.Message);
            await WriteJsonAsync(context, HttpStatusCode.Forbidden, new
            {
                code = exception.Code,
                message = exception.Message
            });
        }
        catch (BadRequestException exception)
        {
            _logger.LogInformation("Bad request ({Error}): {Message}", exception.Error, exception.Message);
            await WriteJsonAsync(context, HttpStatusCode.BadRequest, new
            {
                error = exception.Error,
                message = exception.Message
            });
        }
        catch (ConflictException exception)
        {
            _logger.LogWarning("Conflict: {Message}", exception.Message);
            await WriteJsonAsync(context, HttpStatusCode.Conflict, new
            {
                error = "Conflict",
                message = exception.Message
            });
        }
        catch (KeyNotFoundException exception)
        {
            _logger.LogWarning(exception, "Not found: {Message}", exception.Message);
            // Messages are our own ("Note not found."), but a framework KeyNotFoundException
            // (e.g. a dictionary lookup) carries internal text, so only domain ones pass through.
            await WriteJsonAsync(context, HttpStatusCode.NotFound, new
            {
                error = "NotFound",
                message = IsDomainNotFound(exception) ? exception.Message : "The requested resource was not found."
            });
        }
        catch (UnauthorizedAccessException exception)
        {
            // Genuine authentication failures only (bad credentials, invalid/expired refresh token).
            // Permission failures throw ForbiddenException and map to 403 above.
            _logger.LogWarning("Unauthorized: {Message}", exception.Message);
            await WriteJsonAsync(context, HttpStatusCode.Unauthorized, new
            {
                error = "Unauthorized",
                message = exception.Message
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Unhandled exception occurred.");

            // Missing table / column = schema out of date. Return 503 with a generic hint; the raw
            // PostgreSQL error text is logged only and never sent to the client.
            if (TryGetMissingTableDetails(exception, out var relationMessage))
            {
                _logger.LogWarning("Database schema is out of date (missing table): {Relation}. Run EF Core migrations. See Docs/Deployment/RunMigrationsOnRender.md", relationMessage);
                await WriteJsonAsync(context, HttpStatusCode.ServiceUnavailable, new
                {
                    error = "ServiceUnavailable",
                    message = "The service is temporarily unavailable. Please try again later.",
                    code = "SchemaOutOfDate"
                });
                return;
            }

            if (TryGetMissingColumnDetails(exception, out var columnMessage))
            {
                _logger.LogWarning("Database schema is out of date (missing column): {Column}. Run scripts/apply-missing-columns.sql", columnMessage);
                await WriteJsonAsync(context, HttpStatusCode.ServiceUnavailable, new
                {
                    error = "ServiceUnavailable",
                    message = "The service is temporarily unavailable. Please try again later.",
                    code = "SchemaOutOfDate"
                });
                return;
            }

            await WriteJsonAsync(context, HttpStatusCode.InternalServerError, new
            {
                error = "InternalServerError",
                message = "An unexpected error occurred."
            });
        }
    }

    /// <summary>
    /// True when a KeyNotFoundException was thrown by our services (stack origin in an ASideNote type), so its
    /// short message is safe to show. Framework ones ("The given key 'x' was not present...") get a generic message.
    /// </summary>
    private static bool IsDomainNotFound(KeyNotFoundException ex)
    {
        // Dictionary/collection lookups throw through [StackTraceHidden] helpers, so their TargetSite can be the
        // calling ASideNote method; their message always starts like this and may include the key.
        if (ex.Message.StartsWith("The given key", StringComparison.Ordinal))
            return false;
        var origin = ex.TargetSite?.DeclaringType;
        for (var t = origin; t != null; t = t.DeclaringType)
        {
            if (t.Namespace?.StartsWith("ASideNote.", StringComparison.Ordinal) == true)
                return true;
        }
        return false;
    }

    private static async Task WriteJsonAsync(HttpContext context, HttpStatusCode statusCode, object payload)
    {
        context.Response.Clear();
        context.Response.StatusCode = (int)statusCode;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(payload));
    }

    /// <summary>True if the exception is a PostgreSQL "relation does not exist"; sets relationMessage to the DB error message (for logging only).</summary>
    private static bool TryGetMissingTableDetails(Exception ex, out string? relationMessage)
    {
        relationMessage = null;
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is PostgresException pg && pg.SqlState == "42P01")
            {
                relationMessage = pg.Message;
                return true;
            }
        }
        return false;
    }

    /// <summary>True if the exception is a PostgreSQL "undefined_column" (42703); sets columnMessage to the DB error message (for logging only).</summary>
    private static bool TryGetMissingColumnDetails(Exception ex, out string? columnMessage)
    {
        columnMessage = null;
        for (var e = ex; e != null; e = e.InnerException)
        {
            if (e is PostgresException pg && pg.SqlState == "42703")
            {
                columnMessage = pg.Message;
                return true;
            }
        }
        return false;
    }
}
