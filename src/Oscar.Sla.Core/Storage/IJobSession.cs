namespace Oscar.Sla.Core.Storage;

public interface IJobSession : IJobRepository, IAssignmentStore, IEscalationStore, IAssigneeDirectory, IDisposable
{
    Job? FindBySourceEvent(string sourceEventId);
    StoredRequest? FindRequest(string key);
    void SaveRequest(StoredRequest request);
    void Commit();
}
