namespace Oscar.Sla.Core;

/// <summary>A successfully applied state change, recorded in <see cref = "Job.History"/>.</summary>
public sealed record JobTransition(JobState From, JobState To);
