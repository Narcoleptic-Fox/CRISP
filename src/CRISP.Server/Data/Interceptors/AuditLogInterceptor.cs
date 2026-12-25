using Humanizer;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using CRISP.Server.Data.Entities;
using System.Collections;
using System.Text;
using System.Text.Json;

namespace CRISP.Server.Data.Interceptors
{
    /// <summary>
    /// Captures audit messages and updates audit fields before EF Core saves changes.
    /// </summary>
    public sealed class AuditLogInterceptor : SaveChangesInterceptor
    {
        /// <summary>Stamps the interceptor sets itself, and flags the entry's verb already reports.</summary>
        private static readonly HashSet<string> NotListed =
        [
            nameof(BaseAuditableEntity.CreatedOn),
            nameof(BaseAuditableEntity.CreatedBy),
            nameof(BaseAuditableEntity.UpdatedOn),
            nameof(BaseAuditableEntity.UpdatedBy),
            nameof(BaseAuditableEntity.ArchivingReason),
            nameof(BaseAuditableEntity.IsArchived),
            nameof(BaseAuditableEntity.IsDeleted),
        ];

        private readonly IHttpContextAccessor _httpContextAccessor;

        /// <summary>
        /// Initializes a new instance of the <see cref="AuditLogInterceptor"/> class.
        /// </summary>
        /// <param name="httpContextAccessors">The HTTP context accessor used to identify the current user.</param>
        public AuditLogInterceptor(IHttpContextAccessor httpContextAccessors)
        {
            _httpContextAccessor = httpContextAccessors;
        }

        /// <summary>
        /// Adds audit metadata and system messages before synchronous save changes operations.
        /// </summary>
        /// <param name="eventData">The EF Core save changes event data.</param>
        /// <param name="result">The current interception result.</param>
        /// <returns>The interception result returned by the base interceptor.</returns>
        public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
        {
            AddSystemMessage(eventData.Context);
            return base.SavingChanges(eventData, result);
        }

        /// <summary>
        /// Adds audit metadata and system messages before asynchronous save changes operations.
        /// </summary>
        /// <param name="eventData">The EF Core save changes event data.</param>
        /// <param name="result">The current interception result.</param>
        /// <param name="cancellationToken">A token that cancels the save operation.</param>
        /// <returns>The interception result returned by the base interceptor.</returns>
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            AddSystemMessage(eventData.Context);
            return base.SavingChangesAsync(eventData, result);
        }

        private void AddSystemMessage(DbContext? context)
        {
            if (context is null)
                return;

            var currentUser = _httpContextAccessor.HttpContext?.User?.Identity?.Name ?? "System";

            var messagesToAdd = new List<SystemMessageEntity>();
            foreach (EntityEntry<BaseEntity> entry in context.ChangeTracker.Entries<BaseEntity>())
            {
                if (entry.Entity is not IAudited ||
                    entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                    continue;

                DateTime changedTime = DateTime.UtcNow;
                if (entry.Entity is BaseAuditableEntity stamped)
                {
                    stamped.UpdatedOn = changedTime;
                    stamped.UpdatedBy = currentUser;
                    if (entry.State == EntityState.Added)
                    {
                        stamped.CreatedOn = changedTime;
                        stamped.CreatedBy = currentUser;
                    }
                }

                string entityType = entry.Entity.GetType().Name.Replace("Entity", "");
                string? change = entry.State switch
                {
                    EntityState.Added => $"Added {entityType.Titleize()}",
                    EntityState.Deleted => $"Deleted {entityType.Titleize()} with information {JsonSerializer.Serialize<object>(entry.Entity)}",
                    _ => DescribeUpdate(entry, entityType.Titleize()),
                };

                if (change is null)
                    continue;

                var systemMessage = new SystemMessageEntity
                {
                    Content = $"{currentUser} {change}",
                    EntityType = entityType,
                    EntityId = entry.Entity.Id,
                    Timestamp = changedTime,
                };
                messagesToAdd.Add(systemMessage);
            }
            if (messagesToAdd.Count > 0)
            {
                context.Set<SystemMessageEntity>().AddRange(messagesToAdd);
            }
        }

        /// <summary>
        /// Describes an update, or returns <c>null</c> when nothing worth recording changed, such as a
        /// save that only bumped a concurrency token.
        /// </summary>
        private static string? DescribeUpdate(EntityEntry entry, string entityName)
        {
            // Only a flag that changed in this save counts. An archived record that is edited later is
            // still archived, and calling that edit "Archived" would hide what was edited.
            string? verb = null;
            if (entry.Entity is BaseAuditableEntity entity)
            {
                if (HasChanged(entry, nameof(BaseAuditableEntity.IsDeleted)))
                    verb = entity.IsDeleted ? "Deleted" : "Restored";
                else if (HasChanged(entry, nameof(BaseAuditableEntity.IsArchived)))
                    verb = entity.IsArchived ? "Archived" : "Restored";
            }

            string changes = GetChangeMessage(entry);
            if (changes.Length == 0)
                return verb is null ? null : $"{verb} {entityName}";

            return string.Join(Environment.NewLine, $"{verb ?? "Modified"} {entityName} with", changes);
        }

        private static bool HasChanged(EntityEntry entry, string propertyName)
        {
            PropertyEntry property = entry.Property(propertyName);
            return !Equals(property.OriginalValue, property.CurrentValue);
        }

        private static string GetChangeMessage(EntityEntry entry)
        {
            var changeBuilder = new StringBuilder();
            foreach (PropertyEntry property in entry.Properties)
            {
                if (NotListed.Contains(property.Metadata.Name))
                    continue;
                // Skip unchanged properties
                if (property.IsModified && !Equals(property.OriginalValue, property.CurrentValue))
                {
                    // Skip concurrency tokens and shadow properties
                    if (property.Metadata.IsConcurrencyToken || property.Metadata.IsShadowProperty())
                        continue;

                    string propertyName = property.Metadata.Name;
                    string oldValue = Describe(property.OriginalValue);
                    string newValue = Describe(property.CurrentValue);
                    changeBuilder.AppendLine($"{propertyName}: '{oldValue}' → '{newValue}'");
                }
            }
            return changeBuilder.ToString().TrimEnd(Environment.NewLine.ToCharArray());
        }

        /// <summary>
        /// Renders a property value for the activity log.
        /// </summary>
        /// <remarks>
        /// Collections need their own arm. A property stored through a value converter is still the
        /// CLR collection here — a <c>List&lt;string&gt;</c> behind a JSON converter, say — and
        /// <c>List&lt;T&gt;.ToString()</c> is the type name, so every edit used to read
        /// "System.Collections.Generic.List`1[System.String]" instead of the values. Byte arrays are
        /// counted rather than listed: they are the one collection whose contents are noise.
        /// </remarks>
        internal static string Describe(object? value) => value switch
        {
            null => "null",
            string text => text,
            byte[] bytes => $"{bytes.Length} bytes",
            IEnumerable items => string.Join(", ", items.Cast<object?>().Select(item => item?.ToString() ?? "null")),
            _ => value.ToString() ?? "null",
        };
    }
}
