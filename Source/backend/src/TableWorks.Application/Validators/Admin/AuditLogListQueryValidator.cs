using FluentValidation;
using ASideNote.Application.DTOs.Admin;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Admin;

public sealed class AuditLogListQueryValidator : AbstractValidator<AuditLogListQuery>
{
    public AuditLogListQueryValidator()
    {
        RuleFor(x => x.ActionType).MaximumLength(100);
        RuleFor(x => x).Must(x => x.StartDate is null || x.EndDate is null || x.StartDate <= x.EndDate).WithMessage("StartDate must be on or before EndDate.");
    }
}
