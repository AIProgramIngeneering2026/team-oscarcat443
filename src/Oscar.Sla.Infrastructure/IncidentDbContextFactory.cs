using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Oscar.Sla.Infrastructure;

public sealed class IncidentDbContextFactory : IDesignTimeDbContextFactory<IncidentDbContext>
{
    public IncidentDbContext CreateDbContext(string[] args)
    {
        var connection = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
            ?? "Host=localhost;Database=oscar;Username=oscar";
        return new IncidentDbContext(new DbContextOptionsBuilder<IncidentDbContext>()
            .UseNpgsql(connection).Options);
    }
}
