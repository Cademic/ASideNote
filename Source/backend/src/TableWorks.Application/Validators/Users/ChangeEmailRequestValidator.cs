using FluentValidation;
using ASideNote.Application.DTOs.Users;

namespace ASideNote.Application.Validators.Users;

public sealed class ChangeEmailRequestValidator : AbstractValidator<ChangeEmailRequest>
{
    /// <summary>RFC 5321 practical maximum. The register/profile validators have no explicit cap and the column has no max length.</summary>
    public const int EmailMaxLength = 254;

    public ChangeEmailRequestValidator()
    {
        RuleFor(x => x.NewEmail)
            .NotEmpty().WithMessage("Email is required.")
            .MaximumLength(EmailMaxLength).WithMessage($"Email must not exceed {EmailMaxLength} characters.")
            .EmailAddress().WithMessage("A valid email is required.");

        RuleFor(x => x.CurrentPassword)
            .NotEmpty().WithMessage("Current password is required.");
    }
}
