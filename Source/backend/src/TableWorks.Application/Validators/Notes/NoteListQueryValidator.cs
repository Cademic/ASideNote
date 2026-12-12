using FluentValidation;
using ASideNote.Application.DTOs.Notes;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Notes;

public sealed class NoteListQueryValidator : AbstractValidator<NoteListQuery>
{
    public NoteListQueryValidator()
    {
        RuleFor(x => x.SortBy).MaximumLength(ValidationLimits.MaxSortFieldLength);
        RuleFor(x => x.SortOrder).Must(ValidationLimits.IsValidSortOrder).WithMessage("SortOrder must be asc or desc.");
        RuleFor(x => x.Search).MaximumLength(ValidationLimits.MaxSearchLength);
    }
}
