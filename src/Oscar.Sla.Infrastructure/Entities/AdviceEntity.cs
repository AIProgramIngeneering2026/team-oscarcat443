namespace Oscar.Sla.Infrastructure.Entities;

public sealed class AdviceEntity
{
    public Guid JobId { get; set; }
    public Guid ProposalId { get; set; }
    public required string Advice { get; set; }
    public string? Choice { get; set; }
    public string? Comment { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
}
