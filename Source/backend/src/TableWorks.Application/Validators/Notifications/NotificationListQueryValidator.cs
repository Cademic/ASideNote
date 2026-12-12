using FluentValidation;
using ASideNote.Application.DTOs.Notifications;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.Notifications;

public sealed class NotificationListQueryValidator : AbstractValidator<NotificationListQuery>
{
    public NotificationListQueryValidator()
    {
        RuleFor(x => x.Type).MaximumLength(64);
    }
}
