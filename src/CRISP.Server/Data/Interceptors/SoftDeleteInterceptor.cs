using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using CRISP.Server.Data.Entities;

namespace CRISP.Server.Data.Interceptors;

/// <summary>
/// Converts EF Core delete operations on soft-delete entities into updates that mark rows as deleted.
/// </summary>
public sealed class SoftDeleteInterceptor : SaveChangesInterceptor
{
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly string _currentUser;
    /// <summary>
    /// Initializes a new instance of the <see cref="SoftDeleteInterceptor"/> class.
    /// </summary>
    /// <param name="httpContextAccessors">The HTTP context accessor reserved for current-user context.</param>
    public SoftDeleteInterceptor(IHttpContextAccessor httpContextAccessors)
    {
        _httpContextAccessor = httpContextAccessors;
        _currentUser = _httpContextAccessor.HttpContext?.User?.Identity?.Name ?? "System";
    }

    /// <summary>
    /// Converts synchronous delete operations into soft-delete updates before saving.
    /// </summary>
    /// <param name="eventData">The EF Core save changes event data.</param>
    /// <param name="result">The current interception result.</param>
    /// <returns>The interception result returned by the base interceptor.</returns>
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        UpdateToSoftDelete(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <summary>
    /// Converts asynchronous delete operations into soft-delete updates before saving.
    /// </summary>
    /// <param name="eventData">The EF Core save changes event data.</param>
    /// <param name="result">The current interception result.</param>
    /// <param name="cancellationToken">A token that cancels the save operation.</param>
    /// <returns>The interception result returned by the base interceptor.</returns>
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        UpdateToSoftDelete(eventData.Context);
        return base.SavingChangesAsync(eventData, result);
    }

    private void UpdateToSoftDelete(DbContext? context)
    {
        if (context is null)
            return;
        foreach (EntityEntry<ISoftDelete> entry in context.ChangeTracker.Entries<ISoftDelete>())
        {
            if (entry.State == EntityState.Deleted)
            {
                entry.State = EntityState.Modified;
                entry.Entity.IsDeleted = true;
                KeepOwnedRows(entry);
            }
        }
    }

    /// <summary>
    /// Takes back the cascade EF Core applied to the owned rows of a record that is staying.
    /// </summary>
    /// <remarks>
    /// Removing an owner marks everything it owns (stored files, settings) as deleted as well.
    /// Turning only the owner into an update would still erase those rows, so a restored record
    /// would come back without its files. Owned rows can own rows themselves, hence the recursion.
    /// </remarks>
    private static void KeepOwnedRows(EntityEntry owner)
    {
        foreach (NavigationEntry navigation in owner.Navigations)
        {
            if (navigation.Metadata is not INavigation { ForeignKey.IsOwnership: true, IsOnDependent: false })
                continue;

            IEnumerable<EntityEntry?> ownedRows = navigation switch
            {
                CollectionEntry { CurrentValue: { } rows } collection => rows.Cast<object>().Select(collection.FindEntry).ToList(),
                ReferenceEntry reference => [reference.TargetEntry],
                _ => [],
            };

            foreach (EntityEntry? owned in ownedRows)
            {
                if (owned is not { State: EntityState.Deleted })
                    continue;

                owned.State = EntityState.Unchanged;
                KeepOwnedRows(owned);
            }
        }
    }
}
