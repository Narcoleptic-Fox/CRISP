using System.Text;

namespace CRISP.Core.Items;

/// <summary>
/// Represents a paged item search query with optional item-specific filters.
/// </summary>
[ExportTsInterface]
public sealed record GetItems : PagedQuery<Item>
{
    /// <summary>
    /// Gets the item name filter.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>
    /// Gets the owner filter.
    /// </summary>
    public string? Owner { get; init; }

    /// <summary>
    /// Gets a filter indicating whether active items should be matched.
    /// </summary>
    public bool? IsActive { get; init; }

    /// <summary>
    /// Converts the item filters and base paging values into a URL query string.
    /// </summary>
    /// <returns>A query string containing paging, sorting, and item filters.</returns>
    public override string ToQueryString()
    {
        var builder = new StringBuilder(base.ToQueryString());

        if (Name is not null)
            builder.Append($"&name={Uri.EscapeDataString(Name)}");
        if (Owner is not null)
            builder.Append($"&owner={Uri.EscapeDataString(Owner)}");
        if (IsActive is not null)
            builder.Append($"&isActive={IsActive}");

        return builder.ToString();
    }
}
