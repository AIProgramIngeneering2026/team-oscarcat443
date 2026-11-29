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

public sealed class ApiValidationTests(PostgreSqlFixture fixture) : ApiTestBase(fixture), IClassFixture<PostgreSqlFixture>
{
    [Fact]
    public void Generated_OpenApi_Contains_Security_And_Response_Schemas()
    {
        _contract.AssertGeneratedMetadata();
        _contract.AssertMatchesBuildArtifact();
    }

    [Theory]
    [InlineData(null, null, 400, "missing_idempotency_key")]
    [InlineData("key", "{", 400, "invalid_params")]
    [InlineData("key", "[]", 400, "invalid_params")]
    [InlineData("key", "{\"title\":\"A\"}", 400, "invalid_params")]
    [InlineData("key", "{\"title\":\"A\",\"title\":\"B\"}", 400, "invalid_params")]
    [InlineData("key", "{\"title\":\"A\",\"description\":\"B\",\"category\":\"C\",\"priority\":\"negative\"}", 400, "invalid_params")]
    [InlineData("key", "{\"title\":\"A\",\"description\":\"B\",\"category\":\"C\",\"priority\":\"high\",\"state\":\"CLOSED\"}", 400, "invalid_params")]
    public async Task Creation_Errors_Have_Uniform_Format(string? key, string? body, int status, string code)
    {
        var response = await Create(key, body);

        await Error(response, status, code, "/jobs", "post");
    }


    [Fact]
    public async Task Missing_Job_Unknown_Operation_And_Invalid_Transition_Have_Correct_Status()
    {
        var missing = await _client.GetAsync($"/jobs/{Guid.NewGuid()}");
        var malformed = await _client.GetAsync("/jobs/not-a-uuid");
        var id = await CreateId();
        var unknown = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "hack", @params = new { } });
        var invalid = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "transition", @params = new { to = "CLOSED" } });

        await Error(missing, 404, "job_not_found", "/jobs/{id}", "get");
        await Error(malformed, 400, "invalid_params", "/jobs/{id}", "get");
        await Error(unknown, 400, "unknown_operation", "/jobs/{id}/operations", "post");
        await Error(invalid, 409, "invalid_transition", "/jobs/{id}/operations", "post");
    }


    [Fact]
    public async Task Authentication_And_Operator_Role_Are_Required()
    {
        var id = await CreateId();
        _client.DefaultRequestHeaders.Authorization = null;
        var unauthorized = await _client.GetAsync($"/jobs/{id}");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ReporterToken);
        var read = await _client.GetAsync($"/jobs/{id}");
        var forbidden = await _client.PostAsJsonAsync($"/jobs/{id}/operations",
            new { operation = "transition", @params = new { to = "CANCELLED" } });

        await Error(unauthorized, 401, "unauthorized", "/jobs/{id}", "get");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        await Error(forbidden, 403, "forbidden", "/jobs/{id}/operations", "post");
    }


    [Fact]
    public async Task Oversize_Fields_Bodies_And_Unsupported_Media_Are_Rejected()
    {
        var field = await Create(body: Body.Replace("Network", new string('a', 201)));
        var body = await Create(body: Body.Replace("Network", new string('a', 70000)));
        var mediaType = await _client.PostAsync("/jobs", new StringContent(Body));

        await Error(field, 413, "payload_too_large", "/jobs", "post");
        await Error(body, 413, "payload_too_large", "/jobs", "post");
        await Error(mediaType, 415, "unsupported_media_type", "/jobs", "post");
    }


    [Fact]
    public async Task String_Limits_Count_Unicode_Characters_Not_Utf16_Code_Units()
    {
        var title = string.Concat(Enumerable.Repeat("😀", 200));
        var response = await Create(body: Body.Replace("Network", title));
        Assert.True(response.StatusCode == HttpStatusCode.Created,
            await response.Content.ReadAsStringAsync());
        var body = await _contract.Check(response, "/jobs", "post");
        Assert.Equal(title, body["title"]!.GetValue<string>());
    }


    [Fact]
    public async Task Unknown_Route_And_Method_Use_Error_Envelope()
    {
        var notFound = await _client.GetAsync("/admin/refund");
        var method = await _client.DeleteAsync("/jobs");
        var notFoundBody = JsonNode.Parse(await notFound.Content.ReadAsStringAsync())!;
        var methodBody = JsonNode.Parse(await method.Content.ReadAsStringAsync())!;

        Assert.Equal(HttpStatusCode.NotFound, notFound.StatusCode);
        Assert.NotNull(notFoundBody["error"]!["details"]);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, method.StatusCode);
        Assert.Equal("method_not_allowed", methodBody["error"]!["code"]!.GetValue<string>());
    }

}
