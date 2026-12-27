using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Oscar.Sla.Infrastructure.Entities;

namespace Oscar.Sla.Infrastructure;

public sealed class IncidentDbContext(DbContextOptions<IncidentDbContext> options) : DbContext(options)
{
    public DbSet<JobEntity> Jobs => Set<JobEntity>();
    public DbSet<AdviceEntity> Proposals => Set<AdviceEntity>();
    public DbSet<JobTransitionEntity> Transitions => Set<JobTransitionEntity>();
    public DbSet<JobEventEntity> Events => Set<JobEventEntity>();
    public DbSet<AssigneeEntity> Assignees => Set<AssigneeEntity>();
    public DbSet<AssignmentEntity> Assignments => Set<AssignmentEntity>();
    public DbSet<EscalationEntity> Escalations => Set<EscalationEntity>();
    public DbSet<StoredRequestEntity> Requests => Set<StoredRequestEntity>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<JobEntity>(entity =>
        {
            entity.ToTable("jobs");
            entity.HasKey(job => job.Id);
            entity.Property(job => job.Id).ValueGeneratedNever();
            entity.Property(job => job.State).HasConversion<string>();
            entity.HasIndex(job => job.SourceEventId).IsUnique();
        });
        model.Entity<AdviceEntity>(entity =>
        {
            entity.ToTable("job_advice", table => table.HasCheckConstraint("valid_decision",
                "(choice IS NULL AND comment IS NULL AND decided_at IS NULL) OR " +
                "(choice IS NOT NULL AND choice IN ('accept','reject') AND comment IS NOT NULL " +
                "AND length(trim(comment)) > 0 AND decided_at IS NOT NULL)"));
            entity.HasKey(entry => entry.JobId);
            entity.HasOne<JobEntity>().WithOne().HasForeignKey<AdviceEntity>(entry => entry.JobId);
            entity.HasIndex(entry => entry.ProposalId).IsUnique();
            entity.Property(entry => entry.Advice).HasColumnType("jsonb");
        });
        model.Entity<JobTransitionEntity>(entity =>
        {
            entity.ToTable("job_transitions");
            entity.HasKey(entry => new { entry.JobId, entry.Sequence });
            entity.Property(entry => entry.FromState).HasConversion<string>();
            entity.Property(entry => entry.ToState).HasConversion<string>();
            entity.HasOne<JobEntity>().WithMany().HasForeignKey(entry => entry.JobId);
        });
        model.Entity<JobEventEntity>(entity =>
        {
            entity.ToTable("job_events");
            entity.HasKey(entry => new { entry.JobId, entry.Sequence });
            entity.HasOne<JobEntity>().WithMany().HasForeignKey(entry => entry.JobId);
        });
        model.Entity<AssigneeEntity>(entity =>
        {
            entity.ToTable("assignees");
            entity.HasKey(assignee => assignee.Id);
        });
        model.Entity<AssignmentEntity>(entity =>
        {
            entity.ToTable("assignments");
            entity.HasKey(assignment => assignment.JobId);
            entity.HasOne<JobEntity>().WithMany().HasForeignKey(assignment => assignment.JobId);
            entity.HasOne<AssigneeEntity>().WithMany().HasForeignKey(assignment => assignment.AssigneeId);
        });
        model.Entity<EscalationEntity>(entity =>
        {
            entity.ToTable("escalations");
            entity.HasKey(escalation => new { escalation.JobId, escalation.Reason });
            entity.HasIndex(escalation => escalation.EscalationId).IsUnique();
            entity.HasOne<JobEntity>().WithMany().HasForeignKey(escalation => escalation.JobId);
        });
        model.Entity<StoredRequestEntity>(entity =>
        {
            entity.ToTable("idempotency_keys");
            entity.HasKey(request => request.Key);
            entity.Property(request => request.Response).HasColumnType("jsonb");
            entity.HasOne<JobEntity>().WithMany().HasForeignKey(request => request.JobId);
        });
        foreach (var entity in model.Model.GetEntityTypes())
            foreach (var property in entity.GetProperties())
                property.SetColumnName(JsonNamingPolicy.SnakeCaseLower.ConvertName(property.Name));
    }
}
