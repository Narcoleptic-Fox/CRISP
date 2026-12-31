using CRISP.Core.Common;
using CRISP.Core.Storage;
//#if (IncludeAuth)
using CRISP.Server.Authorization;
//#endif
using CRISP.Server.Common;
using CRISP.Server.Data;
using CRISP.Server.Data.ValueObjects;
using Humanizer;
using Microsoft.AspNetCore.Mvc;

namespace CRISP.Server.Features.Storage;

public static class AttachEndpoint
{
    public static RouteGroupBuilder Map(this RouteGroupBuilder group)
    {
        group.MapPost("/attach", HandleAsync)
        .WithName(nameof(AttachFile))
//#if (IncludeAuth)
        .RequireAuthorization(Policies.WriteAccess)
//#endif
        .Produces<StoredFile>(StatusCodes.Status200OK)
        .ProducesValidationProblem()
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        return group;
    }

    public static async Task<IResult> HandleAsync(
        [FromBody] AttachFile command,
        [FromServices] ICommandService<AttachFile, StoredFile> service,
        CancellationToken cancellationToken)
    {
        var file = await service.Send(command, cancellationToken);
        return Results.Ok(file);
    }
}

/// <summary>
/// Moves an uploaded file out of the scratch area and records it on its owner.
/// </summary>
/// <remarks>
/// Ordered so that no failure can leave a record without a file: storage is asked what it holds, the
/// copy fails when the upload is not there, and only then is anything written to the database.
/// </remarks>
internal sealed class AttachFileService(
    ApplicationDbContext db,
    IObjectStorage storage,
    Uploader uploader,
    ILogger<AttachFileService> logger) : ICommandService<AttachFile, StoredFile>
{
    public async ValueTask<StoredFile> Send(AttachFile command, CancellationToken cancellationToken = default)
    {
        var owner = await FileOwners.LoadAsync(db, command.EntityType, command.EntityId, cancellationToken);
        var (uploaderId, uploadedBy) = await uploader.GetAsync(cancellationToken);

        // The key names an object in a bucket everyone shares, so it is checked against the caller
        // rather than trusted. Without this anyone could attach anyone else's upload.
        if (!ScratchKeys.BelongTo(command.ScratchKey, uploaderId))
            throw RejectedException.Forbidden("That file was not uploaded by you.");

        // What storage holds, not what the client said it would send.
        var uploaded = await storage.GetObjectMetadataAsync(command.ScratchKey, cancellationToken)
            ?? throw RejectedException.Conflict($"'{command.OriginalFileName}' did not finish uploading. Upload it again.");

        var fileId = Guid.NewGuid();
        var ownerType = owner.GetType().Name.Replace("Entity", "").Pluralize();
        var objectKey = $"{ownerType}/{command.EntityId}/files/{fileId}{Path.GetExtension(command.ScratchKey)}";
        await storage.CopyAsync(command.ScratchKey, objectKey, cancellationToken);

        var file = new StoredFileObject
        {
            Id = fileId,
            OriginalFileName = command.OriginalFileName,
            ContentType = uploaded.ContentType,
            SizeBytes = uploaded.SizeBytes,
            ObjectKey = objectKey,
            UploadedOn = DateTimeOffset.UtcNow,
            UploadedBy = uploadedBy
        };
        // Adding to the tracked owner's collection is enough to mark the file Added. db.Entry() cannot
        // be used here: StoredFileObject is an owned shared-type entity, so it is only reachable
        // through its owner's collection entry.
        owner.Files.Add(file);
        await db.SaveChangesAsync(cancellationToken);

        // The file is attached by now, so failing to tidy up must not be reported as a failed upload.
        try
        {
            await storage.DeleteAsync(command.ScratchKey, cancellationToken);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception,
                "Attached file {FileId} but could not delete its scratch copy {ScratchKey}. The bucket's lifecycle rule will expire it.",
                fileId, command.ScratchKey);
        }

        return file.ToStoredFile();
    }
}
