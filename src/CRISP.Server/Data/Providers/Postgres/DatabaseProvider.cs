using CRISP.Server.Data.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CRISP.Server.Data;

/// <summary>
/// Everything that differs between relational providers, for PostgreSQL. The other providers define a
/// class of the same name and shape in their own folder; exactly one is compiled into a solution.
/// </summary>

public static class DatabaseProvider
{
    public const string Name = "PostgreSQL";

    /// <summary>The connection string the parts assemble to, in this provider's dialect.</summary>
    public static string BuildConnectionString(string host, uint port, string database, string user, string password) =>
        $"Host={host};Port={port};Database={database};Username={user};Password={password};";

    /// <summary>Called once at registration; the returned delegate configures every context.</summary>
    public static Action<DbContextOptionsBuilder> CreateConfigurator(string connectionString) =>
        options => options.UseNpgsql(connectionString);

    /// <summary>Design-time configuration for the EF tools; no database needs to be running.</summary>
    public static void ConfigureDesignTime(DbContextOptionsBuilder options) =>
        options.UseNpgsql("Host=127.0.0.1;Port=5432;Database=crisp;Username=postgres;Password=password;");

    /// <summary>The column for an object-storage key, which sits in a unique index.</summary>
    public static PropertyBuilder<string> ObjectKeyColumn(PropertyBuilder<string> property) =>
        property.HasMaxLength(1024);

    /// <summary>
    /// Makes a text column ignore letter case when it is compared, searched, sorted and kept unique.
    /// </summary>
    /// <remarks>
    /// PostgreSQL compares text exactly, so an address typed <c>Ann@</c> and a token saying <c>ann@</c>
    /// would be two people. <c>citext</c> ignores case but carries no length: the validators hold the limit.
    /// </remarks>
    public static PropertyBuilder IgnoreCase(PropertyBuilder property) =>
        property.HasColumnType("citext");

    /// <summary>Model-level setup this provider needs.</summary>
    public static void ConfigureModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasPostgresExtension("citext");
    }

    /// <summary>
    /// Makes a column unique among the records that are not soft-deleted, so a deleted record's value
    /// can be used again.
    /// </summary>
    public static void UniqueWhenNotDeleted<TEntity>(EntityTypeBuilder<TEntity> builder, string propertyName)
        where TEntity : BaseAuditableEntity
    {
        builder.HasIndex(propertyName).IsUnique().HasFilter("\"IsDeleted\" = FALSE");
    }

    /// <summary>Model-wide conventions this provider needs. None here.</summary>
    public static void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
    }
}
