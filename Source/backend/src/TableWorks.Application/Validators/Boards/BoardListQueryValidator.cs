using FluentValidation;
using ASideNote.Application.DTOs.Boards;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Boards;

public sealed class BoardListQueryValidator : AbstractValidator<BoardListQuery>
{
    public BoardListQueryValidator()
    {
        RuleFor(x => x.SortBy).MaximumLength(ValidationLimits.MaxSortFieldLength);
        RuleFor(x => x.SortOrder).Must(ValidationLimits.IsValidSortOrder).WithMessage("SortOrder must be asc or desc.");
        RuleFor(x => x.BoardType).MaximumLength(32);
    }
}
