using FluentValidation;
using ASideNote.Application.DTOs.IndexCards;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.IndexCards;

public sealed class IndexCardListQueryValidator : AbstractValidator<IndexCardListQuery>
{
    public IndexCardListQueryValidator()
    {
        RuleFor(x => x.SortBy).MaximumLength(ValidationLimits.MaxSortFieldLength);
        RuleFor(x => x.SortOrder).Must(ValidationLimits.IsValidSortOrder).WithMessage("SortOrder must be asc or desc.");
        RuleFor(x => x.Search).MaximumLength(ValidationLimits.MaxSearchLength);
    }
}
