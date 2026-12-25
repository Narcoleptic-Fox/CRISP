namespace CRISP.Server.Data.Entities;

/// <summary>
/// Marks an entity whose changes <c>AuditLogInterceptor</c> writes to the activity log.
/// </summary>
/// <remarks>
/// Every <see cref="BaseAuditableEntity"/> has it. Put it on another <see cref="BaseEntity"/> to log
/// its changes without the created, updated, archive and soft-delete columns. Not on an entity that
/// holds a secret: the log records old and new values as text.
/// </remarks>
public interface IAudited;
