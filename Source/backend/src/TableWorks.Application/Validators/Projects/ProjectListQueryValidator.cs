using FluentValidation;
using ASideNote.Application.DTOs.Projects;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Projects;

public sealed class ProjectListQueryValidator : AbstractValidator<ProjectListQuery>
{
    public ProjectListQueryValidator()
    {
        RuleFor(x => x.SortBy).MaximumLength(ValidationLimits.MaxSortFieldLength);
        RuleFor(x => x.SortOrder).Must(ValidationLimits.IsValidSortOrder).WithMessage("SortOrder must be asc or desc.");
        RuleFor(x => x.Status).MaximumLength(32);
    }
}
