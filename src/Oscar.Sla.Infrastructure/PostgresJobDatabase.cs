using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Core.Storage;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Infrastructure;

public sealed class PostgresJobDatabase(string connectionString) : IJobDatabase
{
    public IncidentDbContext CreateContext() => new(
        new DbContextOptionsBuilder<IncidentDbContext>().UseNpgsql(connectionString).Options);

    public void Migrate()
    {
        using var context = CreateContext();
        context.Database.Migrate();
    }

    public void SeedAssignees(IEnumerable<Assignee> assignees)
    {
        using var context = CreateContext();
        using var transaction = context.Database.BeginTransaction();
        context.Database.ExecuteSqlRaw("SELECT pg_advisory_xact_lock(hashtextextended(current_schema() || ':assignees', 0))");
        foreach (var assignee in assignees)
        {
            var entity = context.Assignees.Find(assignee.Id);
            if (entity is null)
                context.Assignees.Add(new AssigneeEntity { Id = assignee.Id, IsActive = assignee.IsActive });
            else
                entity.IsActive = assignee.IsActive;
        }
        context.SaveChanges();
        transaction.Commit();
    }

    public IJobSession Open() => new PostgresJobSession(CreateContext());
}
