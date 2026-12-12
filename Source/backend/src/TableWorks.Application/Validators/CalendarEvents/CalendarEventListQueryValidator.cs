using FluentValidation;
using ASideNote.Application.DTOs.CalendarEvents;
using ASideNote.Application.Validators.Common;

namespace ASideNote.Application.Validators.CalendarEvents;

public sealed class CalendarEventListQueryValidator : AbstractValidator<CalendarEventListQuery>
{
    public CalendarEventListQueryValidator()
    {
        RuleFor(x => x).Must(x => x.From is null || x.To is null || x.From <= x.To).WithMessage("From must be on or before To.");
        RuleFor(x => x).Must(x => x.From is null || x.To is null || (x.To.Value - x.From.Value).TotalDays <= 366 * 2).WithMessage("The date range must not exceed two years.");
    }
}
