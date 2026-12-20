using System.Text;

namespace Oscar.Sla.Core;

/// <summary>
/// An incident as a unit of work. Owns the allowed-transitions rule from
/// docs/job-states.md: an invalid transition is rejected with an explicit
/// <see cref = "InvalidTransitionException"/> and never silently ignored.
/// </summary>
public sealed class Job
{
    private static readonly IReadOnlyDictionary<JobState, IReadOnlySet<JobState>> AllowedTransitions = new Dictionary<JobState, IReadOnlySet<JobState>>
    {
        [JobState.Open] = new HashSet<JobState>
        {
            JobState.InProgress,
            JobState.Escalated,
            JobState.Cancelled
        },
        [JobState.InProgress] = new HashSet<JobState>
        {
            JobState.Escalated,
            JobState.Resolved,
            JobState.Cancelled
        },
        [JobState.Escalated] = new HashSet<JobState>
        {
            JobState.InProgress,
            JobState.Resolved,
            JobState.Cancelled
        },
        [JobState.Resolved] = new HashSet<JobState>
        {
            JobState.Closed,
            JobState.InProgress
        },
        [JobState.Closed] = new HashSet<JobState>(),
        [JobState.Cancelled] = new HashSet<JobState>(),
    };
    private readonly List<JobTransition> _history = new();
    public Job(Guid id, JobState initialState = JobState.Open)
    {
        Id = id;
        State = initialState;
    }

    public Guid Id { get; }
    public JobState State { get; private set; }
    public JobDetails Details { get; private set; } = new("", "", "", "medium");
    public string? Resolution { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; private set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ReactionDueAt { get; private set; }
    public DateTimeOffset ResolutionDueAt { get; private set; }
    public string? CreationCorrelationId { get; private set; }

    private readonly List<JobEvent> _events = new();
    public IReadOnlyList<JobEvent> Events => _events.AsReadOnly();

    public static Job Create(Guid id, JobDetails details, DateTimeOffset now, string? creationCorrelationId = null)
    {
        details.Validate();
        now = new DateTimeOffset(now.UtcTicks - now.UtcTicks % 10, TimeSpan.Zero);
        var job = new Job(id)
        {
            Details = details,
            CreatedAt = now,
            UpdatedAt = now,
            CreationCorrelationId = creationCorrelationId,
        };
        job.CalculateDeadlines();
        job._events.Add(new JobEvent("created", now, null, "OPEN"));
        return job;
    }

    public static Job Restore(JobSnapshot snapshot)
    {
        var job = new Job(snapshot.Id, snapshot.State)
        {
            Details = snapshot.Details,
            Resolution = snapshot.Resolution,
            CreatedAt = snapshot.CreatedAt,
            UpdatedAt = snapshot.UpdatedAt,
            ReactionDueAt = snapshot.ReactionDueAt,
            ResolutionDueAt = snapshot.ResolutionDueAt,
            CreationCorrelationId = snapshot.CreationCorrelationId,
        };
        job._history.AddRange(snapshot.History);
        job._events.AddRange(snapshot.Events);
        return job;
    }

    public JobSnapshot Snapshot() => new(Id, State, Details, Resolution, CreatedAt, UpdatedAt, ReactionDueAt, ResolutionDueAt, History.ToArray(), Events.ToArray(), CreationCorrelationId);
    public void Resolve(string resolution)
    {
        if (string.IsNullOrWhiteSpace(resolution) || resolution.EnumerateRunes().Count() > 10000)
            throw new JobValidationException("resolution", "Resolution must contain 1 to 10000 characters");
        TransitionTo(JobState.Resolved);
        Resolution = resolution;
    }

    public void ChangePriority(string priority)
    {
        JobDetails.ValidatePriority(priority);
        if (State is JobState.Closed or JobState.Cancelled)
            throw new JobValidationException("priority", "A terminal job cannot change priority");
        var before = $"{Details.Priority}|{ReactionDueAt:O}|{ResolutionDueAt:O}";
        Details = Details with
        {
            Priority = priority
        };
        CalculateDeadlines();
        UpdatedAt = Now();
        _events.Add(new JobEvent("priority_changed", UpdatedAt, before, $"{priority}|{ReactionDueAt:O}|{ResolutionDueAt:O}"));
    }

    public void RecordEvent(string kind, string? previous, string? current)
    {
        UpdatedAt = Now();
        _events.Add(new JobEvent(kind, UpdatedAt, previous, current));
    }

    private void CalculateDeadlines()
    {
        var (reactionHours, resolutionHours) = Details.Priority switch
        {
            "critical" => (1, 4),
            "high" => (2, 8),
            "medium" => (4, 24),
            _ => (8, 72),
        };
        ReactionDueAt = CreatedAt.AddHours(reactionHours);
        ResolutionDueAt = CreatedAt.AddHours(resolutionHours);
    }

    private static DateTimeOffset Now()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.UtcTicks - now.UtcTicks % 10, TimeSpan.Zero);
    }

    /// <summary>
    /// Immutable history of applied transitions. Unsuccessful attempts are not recorded.
    /// </summary>
    public IReadOnlyList<JobTransition> History => _history.AsReadOnly();

    /// <summary>
    /// Applies <paramref name = "target"/> if the transition is allowed by the state diagram.
    /// Throws <see cref = "InvalidTransitionException"/> otherwise and leaves the state unchanged.
    /// </summary>
    public void TransitionTo(JobState target)
    {
        if (State == target)
        {
            throw new InvalidTransitionException(State, target);
        }

        if (!AllowedTransitions[State].Contains(target))
        {
            throw new InvalidTransitionException(State, target);
        }

        var from = State;
        State = target;
        _history.Add(new JobTransition(from, target));
        RecordEvent("state_changed", from.ToString(), target.ToString());
    }
}
