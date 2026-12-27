using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Infrastructure.Tests;

public sealed class MigrationTests(PostgreSqlFixture fixture) : IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Migrations_Apply_To_Empty_Database_And_Are_Repeatable()
    {
        using var database = new TestDatabase(fixture, migrate: false);
        using var before = database.Store.CreateContext();
        var appliedBefore = before.Database.GetAppliedMigrations().ToArray();

        database.Store.Migrate();
        database.Store.Migrate();
        using var context = database.Store.CreateContext();
        var applied = context.Database.GetAppliedMigrations().ToArray();
        var pending = context.Database.GetPendingMigrations().ToArray();
        var hasChanges = context.Database.HasPendingModelChanges();

        Assert.Empty(appliedBefore);
        Assert.Equal(3, applied.Length);
        Assert.Empty(context.Proposals);
        Assert.Empty(pending);
        Assert.False(hasChanges);
        Assert.Empty(context.Jobs);
    }
}
