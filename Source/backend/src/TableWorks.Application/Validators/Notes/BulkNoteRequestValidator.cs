using FluentValidation;
using ASideNote.Application.DTOs.Notes;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Notes;

public sealed class BulkNoteRequestValidator : AbstractValidator<BulkNoteRequest>
{
    public BulkNoteRequestValidator()
    {
        RuleFor(x => x.NoteIds)
            .NotEmpty().WithMessage("At least one note ID is required.")
            .Must(ids => ids.Count <= ValidationLimits.MaxBulkIds)
            .WithMessage($"At most {ValidationLimits.MaxBulkIds} note IDs per request.")
            .Must(ids => ids.All(id => id != Guid.Empty))
            .WithMessage("Note IDs must not be empty GUIDs.");

        RuleFor(x => x.Action)
            .NotEmpty().WithMessage("Action is required.")
            .Must(a => a is "delete" or "move")
            .WithMessage("Action must be delete or move.");

        When(x => x.Action == "move", () =>
        {
            RuleFor(x => x.FolderId)
                .NotNull().WithMessage("FolderId is required for move action.");
        });

    }
}
