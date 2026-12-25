using CRISP.Core.Constants;
using FluentValidation;

namespace CRISP.Core.Common;

/// <summary>
/// Keeps every paged query inside bounds the database can serve.
/// </summary>
/// <remarks>
/// Registered once as an open generic, so a new paged query is covered without writing a validator.
/// A query may still have its own validator for its own filters; both run.
/// </remarks>
/// <typeparam name="TQuery">The paged query to validate.</typeparam>
public sealed class PagedQueryValidator<TQuery> : AbstractValidator<TQuery>
    where TQuery : IPagedQuery
{
    /// <summary>
    /// Initializes validation rules for the page number and size.
    /// </summary>
    public PagedQueryValidator()
    {
        RuleFor(x => x.Page)
            .InclusiveBetween(0, Query.MaxPage)
            .WithMessage($"Page must be between 0 and {Query.MaxPage}.");

        RuleFor(x => x.PageSize)
            .InclusiveBetween(1, Query.MaxPageSize)
            .WithMessage($"Page size must be between 1 and {Query.MaxPageSize}.");
    }
}
