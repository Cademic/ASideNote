using FluentValidation;
using ASideNote.Application.DTOs.Users;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Users;

public sealed class UpdatePresenceRequestValidator : AbstractValidator<UpdatePresenceRequest>
{
    public UpdatePresenceRequestValidator()
    {
        RuleFor(x => x).Must(x => x.Leave || x.Interaction || x.Heartbeat).WithMessage("At least one of leave, interaction, or heartbeat must be true.");
    }
}
