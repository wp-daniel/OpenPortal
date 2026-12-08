namespace OpenPortal.SharedKernel.Paging;

/// <summary>Converts a validated, one-based page number to an offset accepted by LINQ's Skip.</summary>
public static class PageOffset
{
    public static int From(int page, int pageSize) => (int)Math.Min((page - 1L) * pageSize, int.MaxValue);
}
