using FluentValidation;
using ASideNote.Application.DTOs.Users;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Users;

public sealed class SendFriendRequestRequestValidator : AbstractValidator<SendFriendRequestRequest>
{
    public SendFriendRequestRequestValidator()
    {
        RuleFor(x => x.ReceiverId).NotEqual(Guid.Empty).WithMessage("ReceiverId is required.");
    }
}
