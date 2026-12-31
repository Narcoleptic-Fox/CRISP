using CRISP.Server.Common;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;

namespace CRISP.Server.Features.Storage;

/// <summary>
/// Finds the entities that can own files. Callers name them by type, so any entity that implements
/// <see cref="IHasStoredFiles"/> works without an endpoint of its own.
/// </summary>
internal static class FileOwners
{
    private static readonly IReadOnlyList<Type> Types =
        [.. typeof(IHasStoredFiles).Assembly.GetTypes().Where(t => typeof(IHasStoredFiles).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract)];

    /// <summary>Loads the owner, tracked, or refuses the request when there is none.</summary>
    /// <param name="db">The database the owner is in.</param>
    /// <param name="entityType">Its type, such as <c>Item</c> or <c>ItemEntity</c>.</param>
    /// <param name="id">Its id.</param>
    /// <param name="cancellationToken">A token that cancels the lookup.</param>
    public static async Task<IHasStoredFiles> LoadAsync(
        ApplicationDbContext db, string entityType, Guid id, CancellationToken cancellationToken)
    {
        var name = entityType.Contains("Entity") ? entityType : $"{entityType}Entity";
        var type = Types.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            ?? throw RejectedException.Invalid($"Entity does not support file attachments: {entityType}");

        return await db.FindAsync(type, [id], cancellationToken) as IHasStoredFiles
            ?? throw RejectedException.NotFound($"Entity not found: {entityType} with ID {id}");
    }
}
