namespace ASideNote.Application.DTOs.Common;

/// <summary>
/// Paging for list endpoints. Values are clamped on bind so one request can't pull unbounded rows:
/// Page is at least 1 (at most MaxPage) and Limit is between 1 and MaxLimit (100).
/// </summary>
public class PaginationRequest
{
    public const int MaxLimit = 100;
    public const int MaxPage = 100_000;

    private int _page = 1;
    private int _limit = 50;

    public int Page
    {
        get => _page;
        set => _page = Math.Clamp(value, 1, MaxPage);
    }

    public int Limit
    {
        get => _limit;
        set => _limit = Math.Clamp(value, 1, MaxLimit);
    }
}
