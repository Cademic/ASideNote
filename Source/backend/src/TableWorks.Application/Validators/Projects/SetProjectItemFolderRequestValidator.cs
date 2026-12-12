using FluentValidation;
using ASideNote.Application.DTOs.Projects;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Projects;

public sealed class SetProjectItemFolderRequestValidator : AbstractValidator<SetProjectItemFolderRequest>
{
    public SetProjectItemFolderRequestValidator()
    {
        RuleFor(x => x.FolderId).NotEqual(Guid.Empty).When(x => x.FolderId.HasValue);
    }
}
