namespace Oscar.Sla.Core.Storage;

public interface IJobDatabase
{
    IJobSession Open();
}
