using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Oscar.Sla.Testing;

namespace Oscar.Sla.Api.Tests;

public abstract class ApiTestBase : IAsyncLifetime
{
    protected const string ReporterToken = "test-reporter-token-not-for-production";

    protected const string OperatorToken = "test-operator-token-not-for-production";

    protected readonly TestDatabase _database;

    protected WebApplication _app = null!;

    protected HttpClient _client = null!;

    protected ResponseContract _contract = null!;

    protected const string Body = """{"title":"Network","description":"Cannot connect","category":"network","priority":"high"}""";


    protected ApiTestBase(PostgreSqlFixture fixture) => _database = new TestDatabase(fixture);


    public async Task InitializeAsync() => await Start();


    protected async Task Start()
    {
        _app = ApiHost.Build([], builder =>
        {
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = _database.ConnectionString,
                ["Access:ReporterToken"] = ReporterToken,
                ["Access:OperatorToken"] = OperatorToken,
                ["Assignees"] = "u-1,u-2",
            });
            Configure(builder);
        });
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", OperatorToken);
        _contract = await ResponseContract.Load(_client);
    }

    protected virtual void Configure(WebApplicationBuilder builder) { }


    protected async Task<HttpResponseMessage> Create(string? key = "key", string? body = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/jobs")
        {
            Content = new StringContent(body ?? Body, Encoding.UTF8, "application/json"),
        };
        if (key is not null)
            request.Headers.Add("Idempotency-Key", key);
        return await _client.SendAsync(request);
    }


    protected async Task<string> CreateId()
    {
        var response = await Create();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await _contract.Check(response, "/jobs", "post");
        return body["id"]!.GetValue<string>();
    }


    protected async Task<JsonNode> Operate(string id, string operation, object parameters)
    {
        var response = await _client.PostAsJsonAsync($"/jobs/{id}/operations", new { operation, @params = parameters });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await _contract.Check(response, "/jobs/{id}/operations", "post");
    }


    protected async Task Error(HttpResponseMessage response, int status, string code, string route, string method)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var body = await _contract.Check(response, route, method);
        Assert.Equal(code, body["error"]!["code"]!.GetValue<string>());
        Assert.False(string.IsNullOrWhiteSpace(body["error"]!["message"]!.GetValue<string>()));
        Assert.IsType<JsonObject>(body["error"]!["details"]);
    }


    public virtual async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        _database.Dispose();
    }

}
