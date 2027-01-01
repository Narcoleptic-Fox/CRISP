using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Json;
using CRISP.Core.Identity;
using CRISP.Server.Data;
using CRISP.Server.Data.Entities;
using CRISP.Server.Features.Identity;
using CRISP.Server.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CRISP.Server.Tests.Integration;

/// <summary>
/// The one way into a deployment that has no users yet.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
[Trait("Category", "Integration")]
[SuppressMessage(
    "xUnit",
    "xUnit1069",
    Justification = "Every test passes Ct, which is TestContext.Current.CancellationToken; the analyzer only sees a direct reference."
)]
public sealed class FirstAdminTests(IntegrationTestFixture fixture)
{
    private const string Email = "ann@crisp.test";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<FirstAdmin.Outcome> EnsureAsync(string email)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        return await FirstAdmin.EnsureAsync(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>(), email, Ct);
    }

    private async Task ChangeUserAsync(string email, Action<UserEntity> change)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        change(await db.Set<UserEntity>().SingleAsync(u => u.Email == email, Ct));
        await db.SaveChangesAsync(Ct);
    }

    private Task<HttpResponseMessage> ListUsersAsync(string email) =>
        fixture.CreateClient(email).GetAsync("/api/v1/Users", Ct);

    [Fact(Timeout = 120_000)]
    public async Task OnAnEmptyDatabase_ThePersonCanSignInAndAddUsers()
    {
        await fixture.ResetDatabaseAsync();
        (await ListUsersAsync(Email)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await EnsureAsync(Email)).ShouldBe(FirstAdmin.Outcome.Created);

        var created = await fixture.CreateClient(Email).PostAsJsonAsync(
            "/api/v1/Users",
            new CreateUser { Username = "bob", Email = "bob@crisp.test", Role = Roles.Viewer, IsActive = true },
            Ct
        );
        created.StatusCode.ShouldBe(HttpStatusCode.Created);
    }

    // The setting may stay in a release job for good, so a later run must not hand the role to anyone.
    [Fact(Timeout = 120_000)]
    public async Task OnceThereIsAnAdmin_NobodyElseGetsTheRole()
    {
        await fixture.ResetDatabaseAsync();
        await EnsureAsync(Email);
        var viewer = await fixture.SeedUserAsync(Roles.Viewer);

        (await EnsureAsync(viewer)).ShouldBe(FirstAdmin.Outcome.AlreadyPresent);
        (await EnsureAsync("stranger@crisp.test")).ShouldBe(FirstAdmin.Outcome.AlreadyPresent);

        (await ListUsersAsync(viewer)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ListUsersAsync("stranger@crisp.test")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    // The way back in after the last admin was deactivated or demoted.
    [Fact(Timeout = 120_000)]
    public async Task WhenNoActiveAdminIsLeft_AnExistingAccountGetsTheRoleBack()
    {
        await fixture.ResetDatabaseAsync();
        await EnsureAsync(Email);
        await ChangeUserAsync(Email, user => user.IsActive = false);
        (await ListUsersAsync(Email)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        (await EnsureAsync(Email)).ShouldBe(FirstAdmin.Outcome.Promoted);

        (await ListUsersAsync(Email)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("ann@crisp.test", null)]
    [InlineData("", "required")]
    [InlineData("ann", "Invalid email format.")]
    public void AnAddressThatCannotBeAnAccount_IsNamedUpFront(string email, string? problem)
    {
        if (problem is null)
            FirstAdmin.FindProblem(email).ShouldBeNull();
        else
            FirstAdmin.FindProblem(email).ShouldNotBeNull().ShouldContain(problem);
    }
}
