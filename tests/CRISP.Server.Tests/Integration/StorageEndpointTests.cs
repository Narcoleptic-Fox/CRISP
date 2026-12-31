using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
//#if (IncludeAuth)
using CRISP.Core.Identity;
//#endif
using CRISP.Core.Items;
using CRISP.Core.Storage;
//#if (IncludeAuth)
using CRISP.Server.Authentication;
//#endif
using CRISP.Server.Common;
using CRISP.Server.Data;
//#if (IncludeAuth)
using CRISP.Server.Data.Entities;
//#endif
using CRISP.Server.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace CRISP.Server.Tests.Integration;

/// <summary>
/// Uploading takes three steps: ask for a URL, send the bytes to storage, attach the file. The middle
/// one happens where the server cannot see it, so nothing may be recorded until the last.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
[Trait("Category", "Integration")]
[SuppressMessage(
    "xUnit",
    "xUnit1069",
    Justification = "Every test passes Ct, which is TestContext.Current.CancellationToken; the analyzer only sees a direct reference."
)]
public sealed class StorageEndpointTests(IntegrationTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpClient Client, Guid ItemId)> ItemAsync()
    {
        await fixture.ResetDatabaseAsync();
        string? editor = null;
        //#if (IncludeAuth)
        editor = await fixture.SeedUserAsync(Roles.Editor);
        //#endif
        var client = fixture.CreateClient(editor);
        var created = await client.PostAsJsonAsync("/api/v1/Items", new CreateItem { Name = "Wrench" }, Ct);
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (client, await created.Content.ReadFromJsonAsync<Guid>(Ct));
    }

    private static CreatePresignedUploadUrl UploadTo(Guid itemId) =>
        new()
        {
            EntityType = "Item",
            EntityId = itemId,
            OriginalFileName = "manual.pdf",
            ContentType = "application/pdf",
            SizeBytes = 5,
        };

    private static async Task<PendingUpload> UploadAsync(HttpClient client, Guid itemId)
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/Storage/upload",
            UploadTo(itemId),
            Ct
        );
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PendingUpload>(Ct))!;
    }

    private static Task<HttpResponseMessage> AttachAsync(HttpClient client, Guid itemId, string scratchKey) =>
        client.PostAsJsonAsync(
            "/api/v1/Storage/attach",
            new AttachFile
            {
                EntityType = "Item",
                EntityId = itemId,
                ScratchKey = scratchKey,
                OriginalFileName = "manual.pdf",
            },
            Ct
        );

    private static async Task<IReadOnlyCollection<StoredFile>> FilesAsync(HttpClient client, Guid itemId) =>
        (await client.GetFromJsonAsync<Item>($"/api/v1/Items/{itemId}", Ct))!.Files;

    [Fact(Timeout = 120_000)]
    public async Task AFile_IsRecordedOnlyOnceItIsAttached()
    {
        var (client, itemId) = await ItemAsync();

        var upload = await UploadAsync(client, itemId);
        (await FilesAsync(client, itemId)).ShouldBeEmpty();

        var response = await AttachAsync(client, itemId, upload.ScratchKey);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        var attached = await response.Content.ReadFromJsonAsync<StoredFile>(Ct);

        var file = (await FilesAsync(client, itemId)).ShouldHaveSingleItem();
        file.Id.ShouldBe(attached!.Id);
        file.Name.ShouldBe("manual.pdf");
        file.ContentType.ShouldBe("application/pdf");
        var uploader = "System";
        //#if (IncludeAuth)
        uploader = "editor";
        //#endif
        file.UploadedBy.ShouldBe(uploader);
    }

    // The scratch object is missing exactly when the browser never finished sending it.
    [Fact(Timeout = 120_000)]
    public async Task AnUploadThatNeverFinished_IsAConflict_AndLeavesNothingBehind()
    {
        var (client, itemId) = await ItemAsync();
        var upload = await UploadAsync(client, itemId);
        await fixture.Factory.Services.GetRequiredService<IObjectStorage>().DeleteAsync(upload.ScratchKey, Ct);

        (await AttachAsync(client, itemId, upload.ScratchKey)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await FilesAsync(client, itemId)).ShouldBeEmpty();
    }

    [Fact(Timeout = 120_000)]
    public async Task AnUpload_CanBeAttachedOnce()
    {
        var (client, itemId) = await ItemAsync();
        var upload = await UploadAsync(client, itemId);
        await AttachAsync(client, itemId, upload.ScratchKey);

        (await AttachAsync(client, itemId, upload.ScratchKey)).StatusCode.ShouldBe(HttpStatusCode.Conflict);

        (await FilesAsync(client, itemId)).Count.ShouldBe(1);
    }

    [Fact(Timeout = 120_000)]
    public async Task AnUnknownOwner_IsRefusedBeforeAnythingIsUploaded()
    {
        var (client, _) = await ItemAsync();
        var command = UploadTo(Guid.NewGuid());

        (await client.PostAsJsonAsync("/api/v1/Storage/upload", command, Ct)).StatusCode.ShouldBe(
            HttpStatusCode.NotFound
        );
        (await client.PostAsJsonAsync("/api/v1/Storage/upload", command with { EntityType = "Nothing" }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact(Timeout = 120_000)]
    public async Task AnAttachedFile_CanBeDownloadedAndDeleted()
    {
        var (client, itemId) = await ItemAsync();
        var upload = await UploadAsync(client, itemId);
        await AttachAsync(client, itemId, upload.ScratchKey);
        var file = (await FilesAsync(client, itemId)).ShouldHaveSingleItem();
        var download = new CreatePresignedDownloadUrl { EntityType = "Item", EntityId = itemId, FileId = file.Id };

        (await client.PutAsJsonAsync("/api/v1/Storage/download", download, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.PutAsJsonAsync("/api/v1/Storage/download", download with { EntityId = Guid.NewGuid() }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await client.DeleteAsync($"/api/v1/Storage/{file.Id}?entityType=Item&entityId={itemId}", Ct))
            .StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await FilesAsync(client, itemId)).ShouldBeEmpty();
    }

    // Any key outside the caller's own scratch folder, a file that is already attached included.
    [Fact(Timeout = 120_000)]
    public async Task AKeyThatWasNotIssuedToTheCaller_IsForbidden()
    {
        var (client, itemId) = await ItemAsync();

        foreach (var key in new[] { ScratchKeys.For(Guid.NewGuid(), ".pdf"), $"Items/{itemId}/files/{Guid.NewGuid()}.pdf" })
            (await AttachAsync(client, itemId, key)).StatusCode.ShouldBe(HttpStatusCode.Forbidden, key);
    }

    //#if (IncludeAuth)
    [Fact(Timeout = 120_000)]
    public async Task AnotherUsersUpload_CannotBeAttached()
    {
        var (editor, itemId) = await ItemAsync();
        var upload = await UploadAsync(editor, itemId);
        var admin = fixture.CreateClient(await fixture.SeedUserAsync(Roles.Admin));

        (await AttachAsync(admin, itemId, upload.ScratchKey)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await AttachAsync(editor, itemId, upload.ScratchKey)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact(Timeout = 120_000)]
    public async Task AnApiKey_CanUpload_UnderItsOwnName()
    {
        var (editor, itemId) = await ItemAsync();
        const string secret = "importer-0123456789";
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(new ApiKeyEntity
            {
                Name = "Importer",
                Prefix = secret[..8],
                KeyHash = ApiKeyAuthOptions.HashKey(secret),
                Roles = [Roles.Editor],
            });
            await db.SaveChangesAsync(Ct);
        }
        var importer = fixture.CreateClient(asUser: null);
        importer.DefaultRequestHeaders.Add(ApiKeyAuthOptions.HeaderName, secret);

        var upload = await UploadAsync(importer, itemId);
        (await AttachAsync(importer, itemId, upload.ScratchKey)).StatusCode.ShouldBe(HttpStatusCode.OK);

        (await FilesAsync(editor, itemId)).ShouldHaveSingleItem().UploadedBy.ShouldBe("Importer");
    }
    //#endif
}
