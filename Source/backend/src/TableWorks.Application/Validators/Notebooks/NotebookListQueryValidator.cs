using FluentValidation;
using ASideNote.Application.DTOs.Notebooks;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Notebooks;

public sealed class NotebookListQueryValidator : AbstractValidator<NotebookListQuery>
{
    public NotebookListQueryValidator()
    {
        RuleFor(x => x.SortBy).MaximumLength(ValidationLimits.MaxSortFieldLength);
        RuleFor(x => x.SortOrder).Must(ValidationLimits.IsValidSortOrder).WithMessage("SortOrder must be asc or desc.");
    }
}
