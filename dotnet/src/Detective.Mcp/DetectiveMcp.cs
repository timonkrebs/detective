using System.Globalization;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Detective.Core;
using Detective.Core.Model;
using Microsoft.Extensions.AI;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Detective.Mcp;

/// <summary>
/// Offers the analyses to AI assistants, such as Claude Code or Codex, through the Model Context Protocol (MCP):
/// what they want to know before they change a file is in the git history rather than in the code.
/// </summary>
public sealed class DetectiveMcp
{
    // Assistants read this before anything else. Some of them load the descriptions of the tools only when they
    // look for one, so it has to say when to do that.
    private const string Instructions = """
        Detective knows what the code of this repository does not show, because it is in the git history: which files
        belong together although nothing in the code says so, where bugs had to be fixed again and again, and which files
        keep getting more complex. It analyzes C# and Angular code; inspect_files knows the history of all other files, too.

        - Before you change files, call inspect_files with them: it names earlier commits that may have done something
          similar, other files that often change along, earlier bug fixes, and what the files must not use.
        - Before you commit or open a pull request, call check_changes: it finds files you may have forgotten and
          dependencies that break a rule of the project.
        - What is worth a refactoring, a review or more tests? See hotspots (complex and often changed), bugfix_hotspots
          (many of the changes fixed a bug), trend_analysis (more complex lately) and hidden_coupling (files that change
          together although neither uses the other).
        - How good is the architecture, and who knows which part? See module_coupling and team_alignment.

        The numbers say what happened in the past. They are a hint where to look and no proof, so read the code, too.
        Modules are projects or folders; .detective/dotnet/config.json can define other ones, also for other code.
        """;

    private static readonly JsonSerializerOptions Json = new(McpJsonUtilities.DefaultOptions)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // or assistants see \u00FC instead of ü
    };

    private static readonly AIJsonSchemaCreateOptions Schema = new() { TransformSchemaNode = WithoutNull };

    private readonly McpServerPrimitiveCollection<McpServerTool> _tools;

    /// <param name="findEngine">The engine for the repository of the current request. Its errors go to the client.</param>
    public DetectiveMcp(Func<DetectiveEngine> findEngine)
    {
        var tools = new DetectiveTools(findEngine);
        _tools = [.. typeof(DetectiveTools).GetMethods()
            .Where(method => method.IsDefined(typeof(McpServerToolAttribute)))
            .Select(method => McpServerTool.Create(method, tools, new() { SerializerOptions = Json, SchemaCreateOptions = Schema }))];
    }

    public void Configure(McpServerOptions options)
    {
        options.ServerInfo = new Implementation
        {
            Name = "detective",
            Title = "Detective .NET",
            Version = typeof(DetectiveMcp).Assembly.GetName().Version!.ToString(3),
        };
        options.ServerInstructions = Instructions;
        options.ToolCollection = _tools;
        options.Filters.Request.CallToolFilters.Add(ExplainErrors);
    }

    /// <summary>
    /// Serves the client that started this process, until it closes the standard input. A folder without a
    /// repository is only reported when a tool is used, so that the client can be set up for all folders.
    /// </summary>
    public static async Task RunAsync(AnalysisOptions options)
    {
        // In a partial clone, Git fetches old files. If it needs a password for that, nobody sees the question.
        Environment.SetEnvironmentVariable("GIT_TERMINAL_PROMPT", "0");
        DetectiveEngine? engine = null;
        object? engineLock = null;
        var mcp = new DetectiveMcp(() => LazyInitializer.EnsureInitialized(ref engine, ref engineLock, () => new DetectiveEngine(options)));
        var serverOptions = new McpServerOptions();
        mcp.Configure(serverOptions);
        await using var server = McpServer.Create(new StdioServerTransport(serverOptions), serverOptions);
        await server.RunAsync();
    }

    /// <summary>
    /// What is optional can also be null in C#, but nobody has to send it, and the results leave it out. Not every
    /// client understands a list of types.
    /// </summary>
    private static JsonNode WithoutNull(AIJsonSchemaCreateContext context, JsonNode schema)
    {
        if (schema is JsonObject property && property["type"] is JsonArray types)
        {
            property["type"] = types.Select(type => type!.GetValue<string>()).Single(type => type != "null");
            property.Remove("default");
        }
        return schema;
    }

    /// <summary>An assistant can only correct itself when it learns what was wrong. By default, it does not.</summary>
    private static McpRequestHandler<CallToolRequestParams, CallToolResult> ExplainErrors(
        McpRequestHandler<CallToolRequestParams, CallToolResult> callTool) => async (request, cancel) =>
    {
        try
        {
            CheckArguments(request);
            return await callTool(request, cancel);
        }
        catch (Exception e) when (e is not (McpException or OperationCanceledException))
        {
            // Names in the repository can contain line breaks. What follows would look like another text of this server.
            throw new McpException(string.Concat(e.Message.Select(c => char.IsControl(c) ? ' ' : c)), e);
        }
    };

    /// <summary>
    /// The errors of the serializer do not say which argument is wrong. A misspelled or negative limit would even be
    /// ignored, and nobody would notice. Some assistants write <c>null</c> for what they leave out.
    /// </summary>
    private static void CheckArguments(RequestContext<CallToolRequestParams> request)
    {
        if (request.MatchedPrimitive is not McpServerTool tool || request.Params?.Arguments is not { } arguments) return;
        var known = tool.ProtocolTool.InputSchema.GetProperty("properties");
        foreach (var (name, value) in arguments.ToList())
        {
            if (!known.TryGetProperty(name, out var schema))
                throw new ArgumentException($"There is no argument '{name}', only {string.Join(", ", known.EnumerateObject().Select(property => property.Name))}.");
            switch (schema.GetProperty("type").GetString())
            {
                case not null when value.ValueKind == JsonValueKind.Null:
                    arguments.Remove(name);
                    break;
                case "integer":
                    arguments[name] = JsonSerializer.SerializeToElement(ToInteger(value) ?? throw Wrong("a whole number from 0 on"));
                    break;
                case "boolean" when value.ValueKind is not (JsonValueKind.True or JsonValueKind.False):
                    throw Wrong("true or false");
                case "string" when value.ValueKind != JsonValueKind.String:
                    throw Wrong("a string");
                case "array" when value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(item => item.ValueKind != JsonValueKind.String):
                    throw Wrong("a list of strings");
            }
            ArgumentException Wrong(string expected) => new($"'{name}' has to be {expected}.");
        }
    }

    /// <summary>Some clients write all numbers with a fraction, such as 5.0, and some models put them into quotes.</summary>
    private static int? ToInteger(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 0 && double.IsInteger(number)
            ? (int)Math.Min(number, int.MaxValue) : null;
    }
}
