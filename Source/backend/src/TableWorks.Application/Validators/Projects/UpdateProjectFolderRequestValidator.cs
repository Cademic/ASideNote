using FluentValidation;
using ASideNote.Application.DTOs.Projects;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Projects;

public sealed class UpdateProjectFolderRequestValidator : AbstractValidator<UpdateProjectFolderRequest>
{
    public UpdateProjectFolderRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Folder name cannot be empty.").MaximumLength(100).When(x => x.Name is not null);
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 100_000).When(x => x.SortOrder.HasValue);
        RuleFor(x => x.TargetProjectId).NotEqual(Guid.Empty).When(x => x.TargetProjectId.HasValue);
    }
}
