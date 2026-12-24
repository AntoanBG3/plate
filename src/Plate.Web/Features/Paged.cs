using Microsoft.EntityFrameworkCore;

namespace Plate.Web.Features;

/// <summary>One page of a long list.</summary>
/// <param name="Total">How many there are on all the pages.</param>
/// <param name="Number">Which page this is, from 1.</param>
/// <param name="Size">The most on a page.</param>
public record Paged<T>(IReadOnlyList<T> Items, int Total, int Number, int Size)
{
    /// <summary>How many pages there are; an empty list has one.</summary>
    public int Pages => PagedQueries.PagesFor(Total, Size);
}

/// <summary>Reading a list a page at a time, so that only the rows shown leave the database.</summary>
public static class PagedQueries
{
    /// <summary>A page of the query. A page past the last one shows the last.</summary>
    /// <param name="sorted">With an order that has no ties, otherwise a row can come on two pages.</param>
    public static async Task<Paged<T>> PageAsync<T>(this IQueryable<T> sorted, int page, int size, CancellationToken ct)
    {
        var total = await sorted.CountAsync(ct);
        var number = Math.Clamp(page, 1, PagesFor(total, size));
        return new Paged<T>(await sorted.Skip((number - 1) * size).Take(size).ToListAsync(ct), total, number, size);
    }

    internal static int PagesFor(int total, int size) => Math.Max(1, (total + size - 1) / size);
}
