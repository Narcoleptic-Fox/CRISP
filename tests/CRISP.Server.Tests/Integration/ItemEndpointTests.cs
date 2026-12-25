using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CRISP.Core.Audit;
using CRISP.Core.Common;
//#if (IncludeAuth)
using CRISP.Core.Identity;
//#endif
using CRISP.Core.Items;
using CRISP.Core.Storage;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;
using CRISP.Server.Common;
using CRISP.Server.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CRISP.Server.Tests.Integration;

/// <summary>
/// The Item slice end to end: real pipeline, real MySQL, real interceptors. This is the worked
/// example a new feature copies, so it is also the suite a new feature's tests copy.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
[Trait("Category", "Integration")]
[SuppressMessage(
    "xUnit",
    "xUnit1069",
    Justification = "Every test passes Ct, which is TestContext.Current.CancellationToken; the analyzer only sees a direct reference."
)]
public sealed class ItemEndpointTests(IntegrationTestFixture fixture)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<HttpClient> EditorAsync()
    {
        await fixture.ResetDatabaseAsync();
        string? editor = null;
        //#if (IncludeAuth)
        editor = await fixture.SeedUserAsync(Roles.Editor);
        //#endif
        return fixture.CreateClient(editor);
    }

    private static async Task<Guid> CreateAsync(
        HttpClient client,
        string name,
        string? owner = null
    )
    {
        var response = await client.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem { Name = name, Owner = owner },
            Ct
        );
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return await response.Content.ReadFromJsonAsync<Guid>(Json, Ct);
    }

    //#if (IncludeAuth)
    [Fact(Timeout = 120_000)]
    public async Task Anonymous_IsRefused()
    {
        await fixture.ResetDatabaseAsync();
        var client = fixture.CreateClient(asUser: null);

        var response = await client.GetAsync("/api/v1/Items", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    // The client hides the write controls from a Viewer; the server is what actually refuses.
    [Fact(Timeout = 120_000)]
    public async Task Viewer_CanRead_ButCannotWrite()
    {
        var editor = await EditorAsync();
        var id = await CreateAsync(editor, "Wrench");
        var viewer = fixture.CreateClient(
            await fixture.SeedUserAsync(Roles.Viewer, "viewer@crisp.test")
        );

        (await viewer.GetAsync("/api/v1/Items", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/v1/Items/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await viewer.GetAsync($"/api/v1/Items/{id}/activity", Ct)).StatusCode.ShouldBe(
            HttpStatusCode.OK
        );

        var create = await viewer.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem { Name = "Hammer" },
            Ct
        );
        create.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        var update = await viewer.PutAsJsonAsync(
            $"/api/v1/Items/{id}",
            new UpdateItem { Id = id, Name = "Spanner" },
            Ct
        );
        update.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await viewer.DeleteAsync($"/api/v1/Items/{id}", Ct)).StatusCode.ShouldBe(
            HttpStatusCode.Forbidden
        );

        // Nothing the Viewer sent changed anything.
        (await editor.GetFromJsonAsync<Item>($"/api/v1/Items/{id}", Json, Ct))!.Name.ShouldBe(
            "Wrench"
        );
    }

    // A valid token with no Users row carries no role claim, so even reads are refused.
    [Fact(Timeout = 120_000)]
    public async Task Unprovisioned_IsRefusedEvenForReads()
    {
        await fixture.ResetDatabaseAsync();
        var stranger = fixture.CreateClient("stranger@crisp.test");

        (await stranger.GetAsync("/api/v1/Items", Ct)).StatusCode.ShouldBe(
            HttpStatusCode.Forbidden
        );
    }

    //#endif

    [Fact(Timeout = 120_000)]
    public async Task Create_ReturnsTheIdAndALocation_AndTheItemCanBeRead()
    {
        var client = await EditorAsync();

        var response = await client.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem
            {
                Name = "Wrench",
                Description = "10mm",
                Owner = "Shop",
            },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = await response.Content.ReadFromJsonAsync<Guid>(Json, Ct);
        response.Headers.Location.ShouldNotBeNull().ToString().ShouldEndWith($"/Items/{id}");

        var item = await client.GetFromJsonAsync<Item>($"/api/v1/Items/{id}", Json, Ct);
        item.ShouldNotBeNull();
        item.Name.ShouldBe("Wrench");
        item.Description.ShouldBe("10mm");
        item.Owner.ShouldBe("Shop");
        item.IsActive.ShouldBeTrue();
    }

    // The audit interceptor stamps CreatedBy from the current user; nothing in the handler sets it.
    [Fact(Timeout = 120_000)]
    public async Task Create_StampsTheAuditFieldsFromTheCaller()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");

        var item = await client.GetFromJsonAsync<Item>($"/api/v1/Items/{id}", Json, Ct);

        item.ShouldNotBeNull();
        var actor = "System";
        //#if (IncludeAuth)
        actor = "editor@crisp.test";
        //#endif
        item.CreatedBy.ShouldBe(actor);
        item.CreatedOn.ShouldBeGreaterThan(DateTime.UtcNow.AddMinutes(-5));
    }

    // Shape validation is the group-level filter's job. A blank name never reaches the handler and
    // comes back as a 400 ValidationProblem naming the property, not as a 500 from the database.
    [Fact(Timeout = 120_000)]
    public async Task Create_WithABlankName_IsAValidationProblem()
    {
        var client = await EditorAsync();

        var response = await client.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem { Name = "" },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct);
        problem.GetProperty("errors").TryGetProperty("Name", out _).ShouldBeTrue();
    }

    // The endpoint filter is only REST's early check. A worker, an event handler or another service
    // resolves the contract directly, and must meet the same rules.
    [Fact(Timeout = 120_000)]
    public async Task Create_CalledWithoutARequest_IsStillValidated()
    {
        var client = await EditorAsync();
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ICreateService<CreateItem>>();

        var rejection = await Should.ThrowAsync<RejectedException>(async () =>
            await service.Send(new CreateItem { Name = "" }, Ct)
        );

        rejection.Errors.Keys.ShouldBe(["Name"]);
        var page = await client.GetFromJsonAsync<PagedResponse<Item>>("/api/v1/Items", Json, Ct);
        page.ShouldNotBeNull().TotalCount.ShouldBe(0);
    }

    // Presigning a file goes straight to object storage with no command service in between, so the
    // endpoint filter is the only thing that validates it.
    [Fact(Timeout = 120_000)]
    public async Task Upload_WithNoEntityType_IsAValidationProblem()
    {
        var client = await EditorAsync();

        var response = await client.PostAsJsonAsync(
            "/api/v1/Storage/upload",
            new CreatePresignedUploadUrl { EntityType = "" },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct);
        problem.GetProperty("errors").TryGetProperty("EntityType", out _).ShouldBeTrue();
    }

    // A uniqueness rule needs the database, so it is enforced in the service and reported as a
    // RejectedException. Its message is the point: the caller is told which name is taken.
    [Fact(Timeout = 120_000)]
    public async Task Create_WithADuplicateName_IsAConflictThatNamesTheDuplicate()
    {
        var client = await EditorAsync();
        await CreateAsync(client, "Wrench");

        var response = await client.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem { Name = "Wrench" },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct);
        problem
            .GetProperty("detail")
            .GetString()
            .ShouldBe("Item with name 'Wrench' already exists.");
        fixture.DeclaredStatuses(nameof(CreateItem)).ShouldContain((int)HttpStatusCode.Conflict);
    }

    [Fact(Timeout = 120_000)]
    public async Task Get_AnUnknownId_IsNotFoundAndSaysWhich()
    {
        var client = await EditorAsync();
        var id = Guid.NewGuid();

        var response = await client.GetAsync($"/api/v1/Items/{id}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, Ct);
        problem.GetProperty("detail").GetString().ShouldBe($"Item with ID '{id}' not found.");
    }

    // The service refuses by throwing, so the status exists only after the exception handler has run.
    [Fact(Timeout = 120_000)]
    public async Task TheRequestLog_RecordsTheStatusTheCallerReceived()
    {
        var editor = await EditorAsync();
        var log = new ConcurrentQueue<string>();
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureLogging(logging => logging.AddProvider(new QueueLogger(log)))
        );
        var client = factory.CreateClient();
        foreach (var header in editor.DefaultRequestHeaders)
            client.DefaultRequestHeaders.Add(header.Key, header.Value);
        var path = $"/api/v1/Items/{Guid.NewGuid()}";

        (await client.GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        // The line is written after the response has gone out, so it can trail the reply by a moment.
        var line = $"Warning: HTTP GET {path} responded 404";
        for (var wait = 0; wait < 50 && !log.Any(l => l.StartsWith(line)); wait++)
            await Task.Delay(20, Ct);
        var logged = log.Where(l => l.StartsWith(line)).ShouldHaveSingleItem();
        //#if (IncludeAuth)
        logged.ShouldContain("User: editor@crisp.test");
        //#endif
    }

    // The bug RouteIdBinder exists to stop: the body carries no id, the URL does. Before the binder
    // this was a 400 for a missing Id the caller had already supplied.
    [Fact(Timeout = 120_000)]
    public async Task Update_TakesTheIdFromTheRoute_NotTheBody()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");

        var response = await client.PutAsJsonAsync(
            $"/api/v1/Items/{id}",
            new
            {
                name = "Torque wrench",
                description = "1/2 inch",
                isActive = true,
            },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var item = await client.GetFromJsonAsync<Item>($"/api/v1/Items/{id}", Json, Ct);
        item.ShouldNotBeNull().Name.ShouldBe("Torque wrench");
    }

    // The route is the authority. A body that names a different item is not trusted over the URL.
    [Fact(Timeout = 120_000)]
    public async Task Update_IgnoresABodyIdThatDisagreesWithTheRoute()
    {
        var client = await EditorAsync();
        var target = await CreateAsync(client, "Wrench");
        var other = await CreateAsync(client, "Hammer");

        var response = await client.PutAsJsonAsync(
            $"/api/v1/Items/{target}",
            new UpdateItem
            {
                Id = other,
                Name = "Renamed",
                IsActive = true,
            },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetFromJsonAsync<Item>($"/api/v1/Items/{target}", Json, Ct))!.Name.ShouldBe(
            "Renamed"
        );
        (await client.GetFromJsonAsync<Item>($"/api/v1/Items/{other}", Json, Ct))!.Name.ShouldBe(
            "Hammer"
        );
    }

    [Fact(Timeout = 120_000)]
    public async Task Update_ToAnotherItemsName_IsAConflict()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");
        await CreateAsync(client, "Hammer");

        var response = await client.PutAsJsonAsync(
            $"/api/v1/Items/{id}",
            new UpdateItem { Name = "Hammer", IsActive = true },
            Ct
        );

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        fixture.DeclaredStatuses(nameof(UpdateItem)).ShouldContain((int)HttpStatusCode.Conflict);
    }

    // The activity feed is written by the audit interceptor on SaveChanges, not by the handler, and
    // the rename message is the one place the Describe() formatting of scalars is visible end to end.
    [Fact(Timeout = 120_000)]
    public async Task Activity_RecordsTheCreateAndTheRename()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");
        await client.PutAsJsonAsync(
            $"/api/v1/Items/{id}",
            new UpdateItem { Name = "Torque wrench", IsActive = true },
            Ct
        );

        var actor = "System";
        //#if (IncludeAuth)
        actor = "editor@crisp.test";
        //#endif
        (await ActivityAsync(client, id)).ShouldBe(
            [$"{actor} Modified Item with\nName: 'Wrench' → 'Torque wrench'", $"{actor} Added Item"]
        );
    }

    // An archived record can still be edited, and the feed has to say what was edited.
    [Fact(Timeout = 120_000)]
    public async Task Activity_RecordsEditsToAnArchivedItem()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");
        await SetArchivedAsync(id, archived: true, "Torque wrench");
        await client.PutAsJsonAsync($"/api/v1/Items/{id}", new UpdateItem { Name = "Spanner", IsActive = true }, Ct);
        await SetArchivedAsync(id, archived: false);

        var activity = await ActivityAsync(client, id);

        activity.Count.ShouldBe(4);
        activity[0].ShouldBe("System Restored Item");
        activity[1].ShouldEndWith("Modified Item with\nName: 'Torque wrench' → 'Spanner'");
        activity[2].ShouldBe("System Archived Item with\nName: 'Wrench' → 'Torque wrench'");
        activity[3].ShouldEndWith("Added Item");
    }

    private async Task SetArchivedAsync(Guid id, bool archived, string? name = null)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var item = await db.Set<ItemEntity>().SingleAsync(i => i.Id == id, Ct);
        item.IsArchived = archived;
        item.Name = name ?? item.Name;
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<string>> ActivityAsync(HttpClient client, Guid id)
    {
        var messages = await client.GetFromJsonAsync<List<SystemMessage>>($"/api/v1/Items/{id}/activity", Json, Ct);
        return [.. messages.ShouldNotBeNull().Select(m => string.Join("\n", m.Content))];
    }

    // Delete is a soft delete: the row stays, the query filter hides it, the API says 404.
    [Fact(Timeout = 120_000)]
    public async Task Delete_HidesTheItemFromEveryRead()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");
        await CreateAsync(client, "Hammer");

        var response = await client.DeleteAsync($"/api/v1/Items/{id}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetAsync($"/api/v1/Items/{id}", Ct)).StatusCode.ShouldBe(
            HttpStatusCode.NotFound
        );
        var page = await client.GetFromJsonAsync<PagedResponse<Item>>("/api/v1/Items", Json, Ct);
        page.ShouldNotBeNull();
        page.TotalCount.ShouldBe(1);
        page.Items.Single().Name.ShouldBe("Hammer");
    }

    [Fact(Timeout = 120_000)]
    public async Task Delete_KeepsTheRowAndItsFiles()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");
        var upload = await client.PostAsJsonAsync(
            "/api/v1/Storage/upload",
            new CreatePresignedUploadUrl
            {
                EntityType = "Item",
                EntityId = id,
                OriginalFileName = "manual.pdf",
                ContentType = "application/pdf",
                SizeBytes = 5,
            },
            Ct
        );
        upload.StatusCode.ShouldBe(HttpStatusCode.OK);

        await client.DeleteAsync($"/api/v1/Items/{id}", Ct);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var item = await db.Set<ItemEntity>().IgnoreQueryFilters().SingleAsync(i => i.Id == id, Ct);
        item.IsDeleted.ShouldBeTrue();
        item.Files.ShouldHaveSingleItem().OriginalFileName.ShouldBe("manual.pdf");
    }

    // Deleting twice under one name also proves that two deleted rows may share it.
    [Fact(Timeout = 120_000)]
    public async Task Delete_FreesTheNameForANewItem()
    {
        var client = await EditorAsync();
        for (var round = 0; round < 2; round++)
        {
            var id = await CreateAsync(client, "Wrench");
            (await client.DeleteAsync($"/api/v1/Items/{id}", Ct)).StatusCode.ShouldBe(
                HttpStatusCode.NoContent
            );
        }

        await CreateAsync(client, "Wrench");
    }

    // The service checks first, but only the index holds when two requests race past that check.
    [Fact(Timeout = 120_000)]
    public async Task TheDatabase_RefusesTwoLiveItemsWithOneName()
    {
        var client = await EditorAsync();
        await CreateAsync(client, "Wrench");

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(new ItemEntity { Name = "Wrench", IsActive = true });

        await Should.ThrowAsync<DbUpdateException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact(Timeout = 120_000)]
    public async Task LetterCase_DoesNotMatter_WhenSearchingOrNaming()
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench", owner: "Ann");

        foreach (var query in new[] { "name=wREN", "owner=aNN" })
        {
            var page = await client.GetFromJsonAsync<PagedResponse<Item>>(
                $"/api/v1/Items?{query}",
                Json,
                Ct
            );
            page.ShouldNotBeNull().Items.ShouldHaveSingleItem(query).Id.ShouldBe(id);
        }

        var duplicate = await client.PostAsJsonAsync(
            "/api/v1/Items",
            new CreateItem { Name = "WRENCH" },
            Ct
        );
        duplicate.StatusCode.ShouldBe(HttpStatusCode.Conflict);
    }

    [Fact(Timeout = 120_000)]
    public async Task List_FiltersAndPages()
    {
        var client = await EditorAsync();
        foreach (var name in new[] { "Wrench A", "Wrench B", "Wrench C", "Hammer" })
            await CreateAsync(client, name, owner: name.StartsWith("Wrench") ? "Shop" : "Site");

        var page = await client.GetFromJsonAsync<PagedResponse<Item>>(
            "/api/v1/Items?name=Wrench&page=0&pageSize=2&sortBy=Name",
            Json,
            Ct
        );

        page.ShouldNotBeNull();
        page.TotalCount.ShouldBe(3);
        page.Items.Select(i => i.Name).ShouldBe(["Wrench A", "Wrench B"]);
    }

    // Built with ToQueryString, so this also proves that a C# client and the server agree on the format.
    [Fact(Timeout = 120_000)]
    public async Task List_HonoursEveryFilterThatToQueryStringWrites()
    {
        var client = await EditorAsync();
        var wrench = await CreateAsync(client, "Wrench & co", owner: "Ann");
        var hammer = await CreateAsync(client, "Hammer", owner: "Ann");
        await CreateAsync(client, "Saw", owner: "Bob");

        async Task<IEnumerable<Guid>> FindAsync(GetItems query) =>
            (
                await client.GetFromJsonAsync<PagedResponse<Item>>(
                    $"/api/v1/Items{query.ToQueryString()}",
                    Json,
                    Ct
                )
            )!.Items.Select(i => i.Id);

        (await FindAsync(new GetItems { Ids = [wrench] })).ShouldBe([wrench]);
        (await FindAsync(new GetItems { Ids = [wrench, hammer] })).ShouldBe([wrench, hammer], ignoreOrder: true);
        (await FindAsync(new GetItems { Name = "Wrench &" })).ShouldBe([wrench]);
        (await FindAsync(new GetItems { Owner = "Ann" })).ShouldBe([wrench, hammer], ignoreOrder: true);
        (await FindAsync(new GetItems { IsActive = false })).ShouldBeEmpty();
        (await FindAsync(new GetItems { SortBy = "Files" })).Count().ShouldBe(3);
    }

    [Theory(Timeout = 120_000)]
    [InlineData("page=-1")]
    [InlineData("page=2147483647")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=1001")]
    public async Task APageOutOfBounds_IsAValidationProblem(string query)
    {
        var client = await EditorAsync();
        var id = await CreateAsync(client, "Wrench");

        foreach (var path in new[] { "/api/v1/Items", $"/api/v1/Items/{id}/activity" })
        {
            var response = await client.GetAsync($"{path}?{query}", Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, path);
        }
    }

    // Every item is active, so the sort has nothing but ties to go on.
    [Fact(Timeout = 120_000)]
    public async Task Paging_ThroughASortWithTies_ReturnsEveryItemOnce()
    {
        var client = await EditorAsync();
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(Enumerable.Range(0, 1001).Select(n => new ItemEntity { Name = $"Item {n}", IsActive = true }));
            await db.SaveChangesAsync(Ct);
        }

        var seen = new List<Guid>();
        for (var page = 0; page < 11; page++)
        {
            var result = await client.GetFromJsonAsync<PagedResponse<Item>>(
                $"/api/v1/Items?page={page}&pageSize=100&sortBy=IsActive",
                Json,
                Ct
            );
            seen.AddRange(result.ShouldNotBeNull().Items.Select(i => i.Id));
        }

        seen.Distinct().Count().ShouldBe(1001);
    }

    [Fact(Timeout = 120_000)]
    public async Task OwnerNames_AreDistinctSuggestions()
    {
        var client = await EditorAsync();
        await CreateAsync(client, "A", owner: "Shop");
        await CreateAsync(client, "B", owner: "Shop");
        await CreateAsync(client, "C", owner: "Site");

        var names = await client.GetFromJsonAsync<List<AutoComplete>>(
            "/api/v1/Items/owners",
            Json,
            Ct
        );

        names.ShouldNotBeNull().Select(n => n.Name).Order().ShouldBe(["Shop", "Site"]);
    }
}
