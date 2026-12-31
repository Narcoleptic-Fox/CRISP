using CRISP.Core.Common;
using CRISP.Core.Storage;
//#if (IncludeAuth)
using CRISP.Server.Authorization;
//#endif
using CRISP.Server.Common;
using CRISP.Server.Data;
using Microsoft.AspNetCore.Mvc;

namespace CRISP.Server.Features.Storage;

public static class UploadEndpoint
{
    public static RouteGroupBuilder Map(this RouteGroupBuilder group)
    {
        group.MapPost("/upload", HandleAsync)
        .WithName("Upload")
//#if (IncludeAuth)
        .RequireAuthorization(Policies.WriteAccess)
//#endif
        .Produces<PendingUpload>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        return group;
    }

    public static async Task<IResult> HandleAsync(
        [FromBody] CreatePresignedUploadUrl command,
        [FromServices] ICommandService<CreatePresignedUploadUrl, PendingUpload> service,
        CancellationToken cancellationToken)
    {
        var upload = await service.Send(command, cancellationToken);
        return Results.Ok(upload);
    }
}

/// <summary>
/// Issues a URL to upload to. Nothing is recorded yet: the bytes may never arrive, so the file is
/// attached to its owner by <see cref="AttachFileService"/> once they have.
/// </summary>
internal sealed class CreateUploadService(ApplicationDbContext db, IObjectStorage storage, Uploader uploader)
    : ICommandService<CreatePresignedUploadUrl, PendingUpload>
{
    public async ValueTask<PendingUpload> Send(CreatePresignedUploadUrl command, CancellationToken cancellationToken = default)
    {
        // Checked again when the file is attached. Asking now saves the caller a pointless upload.
        await FileOwners.LoadAsync(db, command.EntityType, command.EntityId, cancellationToken);
        var (uploaderId, _) = await uploader.GetAsync(cancellationToken);

        var extension = MimeTypes.GetMimeTypeExtensions(command.ContentType).FirstOrDefault() ?? Path.GetExtension(command.OriginalFileName);
        if (!string.IsNullOrWhiteSpace(extension) && !extension.StartsWith('.'))
            extension = $".{extension}";

        var scratchKey = ScratchKeys.For(uploaderId, extension);
        var url = await storage.CreateUploadUrlAsync(
            new ObjectUploadUrlRequest(scratchKey, command.ContentType, command.ExpiresInMinutes),
            cancellationToken);

        return new PendingUpload(scratchKey, url);
    }
}
