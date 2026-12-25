namespace CRISP.Core.Audit;

/// <summary>
/// The window of a record's activity feed to return, newest entry first.
/// </summary>
public sealed record ActivityPage : IPagedQuery
{
    /// <inheritdoc />
    public int? Page { get; init; }

    /// <inheritdoc />
    public int? PageSize { get; init; }
}
