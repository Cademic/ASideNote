using FluentValidation;
using ASideNote.Application.DTOs.Admin;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Admin;

public sealed class AdminNoteListQueryValidator : AbstractValidator<AdminNoteListQuery>
{
    public AdminNoteListQueryValidator()
    {
        RuleFor(x => x.Search).MaximumLength(ValidationLimits.MaxSearchLength);
    }
}
