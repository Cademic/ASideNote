using FluentValidation;
using ASideNote.Application.DTOs.Folders;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Folders;

public sealed class CreateFolderRequestValidator : AbstractValidator<CreateFolderRequest>
{
    public CreateFolderRequestValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ParentFolderId).NotEqual(Guid.Empty).When(x => x.ParentFolderId.HasValue);
    }
}
