using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meridian.Engine;

public static class WorkflowNodeTypes
{
    public const string HumanForm = "human.form";
    public const string Activity = "activity";
    public const string Transform = "transform";
}

/// <summary>
/// A workflow definition split into the engine-owned execution graph and the
/// opaque designer-owned canvas. The engine never reads <see cref="Canvas"/>.
/// </summary>
public sealed record WorkflowDefinitionDocument(
    string DefinitionKey,
    int Version,
    WorkflowExecutionGraph Execution,
    JsonElement Canvas)
{
    public static WorkflowDefinitionDocument FromJson(string json) =>
        WorkflowDefinitionJson.Parse(json);
}

/// <summary>The engine-owned directed acyclic graph.</summary>
public sealed record WorkflowExecutionGraph(
    string EntryNodeId,
    IReadOnlyDictionary<string, WorkflowNode> Nodes,
    IReadOnlyList<WorkflowEdge> Edges);

/// <summary>
/// A single execution node. <see cref="Type"/> is <c>human.form</c>,
/// <c>activity</c>, or <c>transform</c>; fields not applicable to that type
/// remain null.
/// </summary>
public sealed record WorkflowNode
{
    public WorkflowNode(
        string Type,
        string? FormKey = null,
        int? FormVersion = null,
        IReadOnlyList<string>? AssigneeRoles = null,
        string? ActivityKey = null,
        IReadOnlyDictionary<string, string>? InputMap = null,
        RetryPolicy? Retry = null,
        IReadOnlyDictionary<string, string>? OutputMap = null)
    {
        this.Type = Type;
        this.FormKey = FormKey;
        this.FormVersion = FormVersion;
        this.AssigneeRoles = AssigneeRoles ?? Array.Empty<string>();
        this.ActivityKey = ActivityKey;
        this.InputMap = InputMap ?? new Dictionary<string, string>(StringComparer.Ordinal);
        this.Retry = Retry;
        this.OutputMap = OutputMap ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    public string Type { get; init; }

    public string? FormKey { get; init; }

    public int? FormVersion { get; init; }

    public IReadOnlyList<string> AssigneeRoles { get; init; }

    public string? ActivityKey { get; init; }

    public IReadOnlyDictionary<string, string> InputMap { get; init; }

    public RetryPolicy? Retry { get; init; }

    public IReadOnlyDictionary<string, string> OutputMap { get; init; }

    [JsonIgnore]
    public IReadOnlyList<string> AssigneeRolesOrEmpty => AssigneeRoles;

    [JsonIgnore]
    public IReadOnlyDictionary<string, string> InputMapOrEmpty => InputMap;

    [JsonIgnore]
    public IReadOnlyDictionary<string, string> OutputMapOrEmpty => OutputMap;
}

public sealed record RetryPolicy(int MaxAttempts, int BackoffSeconds = 0);

public sealed record WorkflowEdge(
    string From,
    string To,
    string? When = null);

/// <summary>Shared JSON settings for workflow definitions and run state.</summary>
public static class WorkflowJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    public static WorkflowDefinitionDocument Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<WorkflowDefinitionDocument>(json, Options)
            ?? throw new JsonException("Workflow definition JSON was empty.");
    }

    public static WorkflowDefinitionDocument Parse(JsonElement json) =>
        json.Deserialize<WorkflowDefinitionDocument>(Options)
        ?? throw new JsonException("Workflow definition JSON was empty.");

    public static string Serialize(WorkflowDefinitionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, Options);
    }

    public static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, Options);

    public static JsonElement ToElement(object? value) =>
        JsonSerializer.SerializeToElement(value, Options);

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = false
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}

/// <summary>Alias for <see cref="WorkflowJson"/> kept for discoverability.</summary>
public static class WorkflowDefinitionJson
{
    public static JsonSerializerOptions Options => WorkflowJson.Options;

    public static WorkflowDefinitionDocument Parse(string json) =>
        WorkflowJson.Parse(json);

    public static WorkflowDefinitionDocument Parse(JsonElement json) =>
        WorkflowJson.Parse(json);

    public static string Serialize(WorkflowDefinitionDocument document) =>
        WorkflowJson.Serialize(document);
}

/// <summary>
/// Structural definition publishing/lookup. Versions are immutable snapshots.
/// </summary>
public sealed class WorkflowDefinitionRegistry
{
    private readonly Dictionary<(string Key, int Version), WorkflowDefinitionDocument> _definitions =
        new();

    public WorkflowDefinitionDocument Publish(WorkflowDefinitionDocument definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (string.IsNullOrWhiteSpace(definition.DefinitionKey))
        {
            throw new ArgumentException(
                "Workflow definition key must be non-empty.",
                nameof(definition));
        }

        WorkflowDagValidator.EnsureValid(definition);
        _definitions[(definition.DefinitionKey, definition.Version)] = definition;
        return definition;
    }

    public WorkflowDefinitionDocument Get(string definitionKey, int version) =>
        _definitions.TryGetValue((definitionKey, version), out var definition)
            ? definition
            : throw new KeyNotFoundException(
                $"Workflow definition '{definitionKey}' version {version} is not published.");

    public WorkflowDefinitionDocument GetLatest(string definitionKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);
        var match = _definitions
            .Where(pair => string.Equals(pair.Key.Key, definitionKey, StringComparison.Ordinal))
            .OrderByDescending(pair => pair.Key.Version)
            .Select(pair => pair.Value)
            .FirstOrDefault();

        return match
            ?? throw new KeyNotFoundException(
                $"No version of workflow definition '{definitionKey}' is published.");
    }

    public bool TryGetLatest(
        string definitionKey,
        out WorkflowDefinitionDocument? definition)
    {
        var match = _definitions
            .Where(pair => string.Equals(pair.Key.Key, definitionKey, StringComparison.Ordinal))
            .OrderByDescending(pair => pair.Key.Version)
            .Select(pair => pair.Value)
            .FirstOrDefault();

        definition = match;
        return match is not null;
    }
}