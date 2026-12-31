using CRISP.Core.Storage;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;
using Microsoft.AspNetCore.Mvc;
//#if (IncludeAuth)
using CRISP.Server.Authorization;
//#endif
using CRISP.Server.Common;

namespace CRISP.Server.Features.Storage;

public static class DownloadEndpoint
{
    public static RouteGroupBuilder Map(this RouteGroupBuilder group)
    {
        group.MapPut("/download", HandleAsync)
        .WithName("Download")
//#if (IncludeAuth)
        .RequireAuthorization(Policies.ReadAccess)
//#endif
        .Produces<PresignedUrl>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    public static async Task<IResult> HandleAsync(
       [FromBody] CreatePresignedDownloadUrl command,
       [FromServices] IObjectStorage service,
       [FromServices] ApplicationDbContext db,
       CancellationToken cancellationToken)
    {
        var owner = await FileOwners.LoadAsync(db, command.EntityType, command.EntityId, cancellationToken);

        // The thumbnail is stored outside the Files collection, so fall back to it when the
        // requested id isn't an attached file (lets a single download flow serve both).
        var storedFile = owner.Files.FirstOrDefault(f => f.Id == command.FileId);
        if (storedFile is null && owner is IHasThumbnail hasThumbnail && hasThumbnail.Thumbnail?.Id == command.FileId)
            storedFile = hasThumbnail.Thumbnail;
        if (storedFile is null)
            return Results.BadRequest($"File ID {command.FileId} is not associated with entity {command.EntityType} with ID {command.EntityId}");

        var request = new ObjectDownloadUrlRequest(
            storedFile.ObjectKey,
            command.ExpiresInMinutes,
            storedFile.OriginalFileName);
        var result = await service.CreateDownloadUrlAsync(request, cancellationToken);
        return Results.Ok(result);
    }
}
