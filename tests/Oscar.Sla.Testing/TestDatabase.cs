using Npgsql;
using Oscar.Sla.Infrastructure;
using Testcontainers.PostgreSql;
using Xunit;

namespace Oscar.Sla.Testing;

public sealed class TestDatabase : IDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _schema = "test_" + Guid.NewGuid().ToString("N");
    public string ConnectionString { get; }
    public PostgresJobDatabase Store { get; }

    public TestDatabase(PostgreSqlFixture fixture, bool migrate = true)
    {
        _adminConnectionString = fixture.ConnectionString;
        using var connection = new NpgsqlConnection(_adminConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
        command.ExecuteNonQuery();
        ConnectionString = new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            SearchPath = _schema,
            Pooling = false,
        }.ToString();
        Store = new PostgresJobDatabase(ConnectionString);
        if (migrate)
            Store.Migrate();
    }

    public void Execute(string sql)
    {
        using var connection = new NpgsqlConnection(ConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand(sql, connection);
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        using var connection = new NpgsqlConnection(_adminConnectionString);
        connection.Open();
        using var command = new NpgsqlCommand($"DROP SCHEMA \"{_schema}\" CASCADE", connection);
        command.ExecuteNonQuery();
    }
}
