using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public sealed class HealthTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Theory]
    [InlineData(true, HttpStatusCode.OK, "ready")]
    [InlineData(false, HttpStatusCode.ServiceUnavailable, "not_ready")]
    public async Task Public_Probes_Separate_Process_Liveness_From_Database_Readiness(
        bool databaseConfigured, HttpStatusCode readyStatus, string readyBody)
    {
        using var database = new TestDatabase(fixture, migrate: false);
        await using var app = ApiHost.Build([], builder =>
        {
            builder.WebHost.UseTestServer();
            if (databaseConfigured)
                builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = database.ConnectionString,
                });
            else
                builder.Configuration["ConnectionStrings:Postgres"] = "";
        });
        await app.StartAsync();
        using var client = app.GetTestClient();

        using var live = await client.GetAsync("/health/live");
        using var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("alive", await Status(live));
        Assert.Equal(readyStatus, ready.StatusCode);
        Assert.Equal(readyBody, await Status(ready));
    }

    private static async Task<string?> Status(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["status"]?.GetValue<string>();
}
