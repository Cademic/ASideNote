using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.Interfaces;

namespace ASideNote.API.Filters;

/// <summary>
/// Global MVC filter: on every endpoint that requires authorization ([Authorize]), an authenticated
/// user whose email is not verified gets 403 { "code": "email_unverified", "message": ... }.
/// Anonymous endpoints and actions marked [AllowUnverifiedEmail] are skipped.
/// </summary>
public sealed class RequireVerifiedEmailFilter : IAsyncAuthorizationFilter
{
    private readonly IEmailVerificationStatusService _verificationStatus;
    private readonly ICurrentUserService _currentUserService;

    public RequireVerifiedEmailFilter(
        IEmailVerificationStatusService verificationStatus,
        ICurrentUserService currentUserService)
    {
        _verificationStatus = verificationStatus;
        _currentUserService = currentUserService;
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var metadata = context.ActionDescriptor.EndpointMetadata;

        var requiresAuthorization = metadata.OfType<IAuthorizeData>().Any();
        if (!requiresAuthorization || metadata.OfType<IAllowAnonymous>().Any())
            return;

        if (metadata.OfType<AllowUnverifiedEmailAttribute>().Any())
            return;

        if (!_currentUserService.IsAuthenticated)
            return; // AuthorizationMiddleware already challenges unauthenticated requests with 401.

        var status = await _verificationStatus.GetStatusAsync(
            _currentUserService.UserId, context.HttpContext.RequestAborted);

        switch (status)
        {
            case EmailVerificationStatus.Verified:
                return;
            case EmailVerificationStatus.UserNotFound:
                // Token for a user that no longer exists (deleted): treat as an authentication failure.
                context.Result = new UnauthorizedObjectResult(new
                {
                    error = "Unauthorized",
                    message = "Account not found."
                });
                return;
            default:
                context.Result = new ObjectResult(new
                {
                    code = ForbiddenException.EmailUnverifiedCode,
                    message = "Please verify your email address to continue."
                })
                {
                    StatusCode = StatusCodes.Status403Forbidden
                };
                return;
        }
    }
}
