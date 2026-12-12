using FluentValidation;
using ASideNote.Application.DTOs.Projects;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Projects;

public sealed class CreateProjectFolderRequestValidator : AbstractValidator<CreateProjectFolderRequest>
{
    public CreateProjectFolderRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().WithMessage("Folder name is required.").MaximumLength(100);
        RuleFor(x => x.SortOrder).InclusiveBetween(0, 100_000).When(x => x.SortOrder.HasValue);
    }
}
