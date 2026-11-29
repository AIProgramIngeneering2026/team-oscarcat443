using System.Globalization;
using System.Text.Json.Nodes;
using Json.Schema;

namespace Oscar.Sla.Api.Tests;

public sealed class ResponseContract
{
    private readonly JsonNode _document;

    private ResponseContract(JsonNode document) => _document = document;

    public static async Task<ResponseContract> Load(HttpClient client)
    {
        var response = await client.GetAsync("/openapi/v1.json");
        response.EnsureSuccessStatusCode();
        var document = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return new ResponseContract(document);
    }

    public async Task<JsonNode> Check(
        HttpResponseMessage response,
        string route,
        string method)
    {
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        var definition = _document["paths"]![route]![method]!["responses"]!;
        var status = ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture);
        var entry = definition[status] ?? definition["default"];
        Assert.NotNull(entry);
        var schema = entry["content"]!["application/json"]!["schema"]!.DeepClone();
        var root = new JsonObject
        {
            ["$ref"] = schema["$ref"]!.GetValue<string>(),
            ["components"] = _document["components"]!.DeepClone(),
        };
        var result = JsonSchema.FromText(root.ToJsonString()).Evaluate(body,
            new EvaluationOptions
            {
                RequireFormatValidation = true,
                OutputFormat = OutputFormat.List,
            });

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(result.IsValid, $"Response violates {route} {method} {status}: {body}");
        return body;
    }

    public void AssertGeneratedMetadata()
    {
        Assert.Equal("3.1.1", _document["openapi"]!.GetValue<string>());
        Assert.NotNull(_document["components"]!["securitySchemes"]!["bearerAuth"]);
        Assert.NotNull(_document["components"]!["schemas"]!["JobResponse"]);
        Assert.NotNull(_document["components"]!["schemas"]!["ErrorResponse"]);
        Assert.NotNull(_document["security"]);
    }

    public void AssertMatchesBuildArtifact()
    {
        var path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory,
            "../../../../../docs/api/openapi.json"));
        var artifact = JsonNode.Parse(File.ReadAllText(path))!;
        var runtime = _document.DeepClone();
        RemoveEnvironmentMetadata(artifact);
        RemoveEnvironmentMetadata(runtime);

        Assert.True(JsonNode.DeepEquals(artifact, runtime));
    }

    private static void RemoveEnvironmentMetadata(JsonNode document)
    {
        document.AsObject().Remove("servers");
    }
}
