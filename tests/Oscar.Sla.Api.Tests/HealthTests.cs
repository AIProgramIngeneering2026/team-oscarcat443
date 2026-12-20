using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        if (databaseConfigured)
            await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(timeout.Token);

        using var live = await client.GetAsync("/health/live");
        using var ready = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("alive", await Status(live));
        Assert.Equal(readyStatus, ready.StatusCode);
        Assert.Equal(readyBody, await Status(ready));
    }

    [Fact]
    public async Task Readiness_Timeout_Does_Not_Cancel_Startup()
    {
        using var database = new TestDatabase(fixture, migrate: false);
        await using var app = ApiHost.Build([], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Configuration["ConnectionStrings:Postgres"] = database.ConnectionString;
        });
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var connection = new NpgsqlConnection(database.ConnectionString);
        await connection.OpenAsync(timeout.Token);
        await using var transaction = await connection.BeginTransactionAsync(timeout.Token);
        await using var holdSeed = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':assignees', 0))", connection, transaction);
        await holdSeed.ExecuteNonQueryAsync(timeout.Token);
        await using var seedWaiting = new NpgsqlCommand("""
            SELECT EXISTS (
                SELECT 1
                FROM pg_locks holder
                JOIN pg_locks waiter USING (locktype, database, classid, objid, objsubid)
                WHERE holder.pid = pg_backend_pid() AND holder.locktype = 'advisory'
                    AND holder.granted AND NOT waiter.granted
            )
            """, connection, transaction);

        using var unready = await client.GetAsync("/health/ready", timeout.Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, unready.StatusCode);
        Assert.Equal("not_ready", await Status(unready));
        while (await seedWaiting.ExecuteScalarAsync(timeout.Token) is not true)
            await Task.Delay(50, timeout.Token);

        using var live = await client.GetAsync("/health/live", timeout.Token);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        await transaction.RollbackAsync(timeout.Token);
        await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync(timeout.Token);
        using var ready = await client.GetAsync("/health/ready", timeout.Token);

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("ready", await Status(ready));
    }

    private static async Task<string?> Status(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())?["status"]?.GetValue<string>();
}
