using System.Text.Json.Nodes;

namespace KnowYourAgentWebsite.Tests.Infrastructure;

static class SecretsFile
{
	// Configuration keys are case-insensitive, so the assertions on them are too
	static readonly JsonNodeOptions _jsonNodeOptions = new() { PropertyNameCaseInsensitive = true };

	public static async Task<JsonObject> ReadAsync(string filePath) =>
		JsonNode.Parse(await File.ReadAllTextAsync(filePath), _jsonNodeOptions) as JsonObject
			?? throw new AssertionException($"'{filePath}' does not contain a JSON object");
}
