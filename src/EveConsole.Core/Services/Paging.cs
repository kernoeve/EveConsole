namespace EveConsole.Services;

/// <summary>Pages of a list too long to read whole.</summary>
public static class Paging
{
    /// <summary>How many rows come before a page (from 1). A page past the end is the last one: the list may have shrunk since.</summary>
    public static int Offset(long total, int page, int pageSize)
    {
        var pages = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        return (Math.Clamp(page, 1, pages) - 1) * pageSize;
    }
}
