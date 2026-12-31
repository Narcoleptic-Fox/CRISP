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

    /// <summary>Resolves a name such as <c>Item</c> or <c>ItemEntity</c>, or returns <c>null</c>.</summary>
    public static Type? FindType(string entityType)
    {
        var name = entityType.Contains("Entity") ? entityType : $"{entityType}Entity";
        return Types.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Loads the owner, tracked, or refuses the request when there is none.</summary>
    public static async Task<IHasStoredFiles> LoadAsync(
        ApplicationDbContext db, string entityType, Guid id, CancellationToken cancellationToken)
    {
        var type = FindType(entityType)
            ?? throw RejectedException.Invalid($"Entity does not support file attachments: {entityType}");

        return await db.FindAsync(type, [id], cancellationToken) as IHasStoredFiles
            ?? throw RejectedException.NotFound($"Entity not found: {entityType} with ID {id}");
    }
}
