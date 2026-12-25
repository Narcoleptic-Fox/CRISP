using CRISP.Core.Audit;
using CRISP.Core.Extensions;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
//#if (IncludeAuth)
using CRISP.Server.Authorization;
//#endif

namespace CRISP.Server.Features;

public static class GetActivityEndpoint
{
    public static RouteGroupBuilder Map<TEntity>(this RouteGroupBuilder group)
        where TEntity : BaseEntity, IAudited
    {
        var entityType = typeof(TEntity).Name.Replace("Entity", "");
        group.MapGet("/{Id}/activity", HandleAsync<TEntity>)
        .WithName($"Get{entityType}Activity")
//#if (IncludeAuth)
        .RequireAuthorization(Policies.ReadAccess)
//#endif
        .Produces<IEnumerable<SystemMessage>>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest);

        return group;
    }

    public static async Task<IResult> HandleAsync<TEntity>(
        Guid id,
        [FromServices] ApplicationDbContext db,
        [AsParameters] ActivityPage page,
        CancellationToken cancellationToken = default)
        where TEntity : BaseEntity, IAudited
    {
        var entityType = typeof(TEntity).Name.Replace("Entity", "");
        var entities = from e in db.Set<SystemMessageEntity>().AsNoTracking()
                       where e.EntityType == entityType && e.EntityId == id
                       orderby e.Timestamp descending, e.Id
                       select e;

        var messages = await entities.ProjectToSystemMessage()
                               .ToPaged(page.Page, page.PageSize)
                               .ToListAsync(cancellationToken);

        return Results.Ok(messages);
    }
}
