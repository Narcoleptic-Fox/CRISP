using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CRISP.Server.Data;

/// <summary>
/// Makes text search on SQLite ignore letter case, as it does on the other providers.
/// </summary>
/// <remarks>
/// EF Core translates <c>string.Contains</c> to SQLite's <c>instr</c>, which compares exact bytes and
/// takes no notice of a column's collation. SQLite lets a connection replace a built-in function, so
/// this one supplies an <c>instr</c> that ignores case and every query stays as written.
/// </remarks>
public sealed class SqliteTextSearchInterceptor : DbConnectionInterceptor
{
    /// <inheritdoc />
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        ReplaceInstr(connection);
        base.ConnectionOpened(connection, eventData);
    }

    /// <inheritdoc />
    public override Task ConnectionOpenedAsync(
        DbConnection connection,
        ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        ReplaceInstr(connection);
        return base.ConnectionOpenedAsync(connection, eventData, cancellationToken);
    }

    private static void ReplaceInstr(DbConnection connection) =>
        ((SqliteConnection)connection).CreateFunction<string?, string?, long?>(
            "instr",
            (text, term) => text is null || term is null
                ? null
                : text.IndexOf(term, StringComparison.OrdinalIgnoreCase) + 1,
            isDeterministic: true);
}
