using FluentValidation;
using ASideNote.Application.DTOs.Admin;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Admin;

public sealed class AdminUserListQueryValidator : AbstractValidator<AdminUserListQuery>
{
    public AdminUserListQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(ValidationLimits.MaxSearchLength);
        RuleFor(x => x.Role).MaximumLength(32);
    }
}
