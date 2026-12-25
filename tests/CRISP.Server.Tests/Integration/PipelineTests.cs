using System.Diagnostics.CodeAnalysis;
using System.Net;
using CRISP.Server.Tests.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace CRISP.Server.Tests.Integration;

/// <summary>
/// What depends on the order of the middleware in Program, which no unit test of one middleware sees.
/// </summary>
[Collection(IntegrationTestCollection.Name)]
[Trait("Category", "Integration")]
[SuppressMessage(
    "xUnit",
    "xUnit1069",
    Justification = "Every test passes Ct, which is TestContext.Current.CancellationToken; the analyzer only sees a direct reference."
)]
public sealed class PipelineTests(IntegrationTestFixture fixture)
{
    private const string UnknownPath = "/api/v1/no-such-endpoint";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The orchestrator replaces an instance whose probe fails, so a burst of visitors sharing the
    // load balancer's address must not be able to take a healthy one down.
    [Fact(Timeout = 120_000)]
    public async Task HealthChecksAndPages_AreNeverRateLimited()
    {
        using var factory = fixture.CreateFactory(
            new Dictionary<string, string?>
            {
                ["RateLimiting:AnonymousPermitLimitPerMinute"] = "2",
            }
        );
        var client = WithSpa(factory).CreateClient();

        for (var request = 0; request < 2; request++)
            await client.GetAsync(UnknownPath, Ct);
        (await client.GetAsync(UnknownPath, Ct)).StatusCode.ShouldBe(
            HttpStatusCode.TooManyRequests,
            "the limit has to be reached for this test to mean anything"
        );

        foreach (var path in new[] { "/healthz", "/health", "/items/42" })
            (await client.GetAsync(path, Ct)).StatusCode.ShouldBe(HttpStatusCode.OK, path);
    }

    [Fact(Timeout = 120_000)]
    public async Task AnUnknownApiAddress_IsNotFound_NotThePage()
    {
        var client = WithSpa(fixture.Factory).CreateClient();

        var api = await client.GetAsync(UnknownPath, Ct);
        api.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        api.Content.Headers.ContentType!.MediaType.ShouldBe("application/problem+json");

        (await client.GetStringAsync("/items/42", Ct)).ShouldBe("<html>spa</html>");
    }

    [Fact(Timeout = 120_000)]
    public async Task StaticFiles_AreCompressed_AndCarryTheSecurityHeaders()
    {
        var client = WithSpa(fixture.Factory).CreateClient();
        client.DefaultRequestHeaders.Add("Accept-Encoding", "gzip");

        var script = await client.GetAsync("/app.js", Ct);

        script.StatusCode.ShouldBe(HttpStatusCode.OK);
        script.Content.Headers.ContentEncoding.ShouldBe(["gzip"]);
        script.Headers.GetValues("X-Content-Type-Options").ShouldBe(["nosniff"]);
    }

    private static WebApplicationFactory<Program> WithSpa(
        CrispServerApplicationFactory factory
    )
    {
        var root = Directory.CreateTempSubdirectory("crisp-spa").FullName;
        File.WriteAllText(Path.Combine(root, "index.html"), "<html>spa</html>");
        File.WriteAllText(Path.Combine(root, "app.js"), new string('x', 10_000));
        return factory.WithWebHostBuilder(builder => builder.UseWebRoot(root));
    }
}
