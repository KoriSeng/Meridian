using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Engine;
using Meridian.Persistence.Postgres.Models;

namespace Meridian.Persistence.Postgres;

/// <summary>Actor metadata persisted in <c>workflow_runs.state_json</c>.</summary>
public sealed record PersistedRunState(
    ActorContext? StartedBy = null,
    string? TraceState = null,
    string? ErrorMessage = null);

/// <summary>
/// Maps PostgreSQL records to the engine's version-pinned run state and back.
/// Kept in the persistence assembly so the API and worker share exactly the
/// same reconstruction semantics.
/// </summary>
public static class WorkflowStateMapper
{
    public static WorkflowDefinitionDocument ToDefinitionDocument(
        WorkflowDefinitionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        var execution = JsonSerializer.Deserialize<WorkflowExecutionGraph>(
            record.ExecutionJson,
            WorkflowJson.Options)
            ?? throw new InvalidDataException(
                $"Workflow definition '{record.DefinitionKey}' v{record.Version} " +
                "has an empty execution graph.");

        return new WorkflowDefinitionDocument(
            record.DefinitionKey,
            record.Version,
            execution,
            ParseJson(record.CanvasJson));
    }

    public static WorkflowRunState ToRunState(
        WorkflowRunRecord record,
        WorkflowDefinitionDocument definition,
        IReadOnlyList<WorkflowStepRecord> steps,
        string? traceParentOverride = null)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(steps);

        var persisted = DeserializeState(record.StateJson);
        var startedBy = persisted?.StartedBy
            ?? new ActorContext(record.StartedBy, Array.Empty<string>());

        var run = new WorkflowRunState
        {
            RunId = record.Id,
            TenantId = record.TenantId,
            DefinitionKey = record.DefinitionKey,
            DefinitionVersion = record.DefinitionVersion,
            Definition = definition,
            Status = ParseRunStatus(record.Status),
            CurrentNodeId = record.CurrentNodeId,
            Input = ParseJson(record.InputJson),
            StartedBy = startedBy,
            TraceParent = traceParentOverride ?? record.TraceParent,
            CreatedAt = record.CreatedAt,
            UpdatedAt = record.UpdatedAt,
            CompletedAt = record.CompletedAt,
            ErrorMessage = persisted?.ErrorMessage
        };

        foreach (var stepRecord in LatestAttemptPerNode(steps))
        {
            run.Steps[stepRecord.NodeId] = ToStepState(stepRecord);
        }

        return run;
    }

    public static WorkflowStepState ToStepState(WorkflowStepRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        return new WorkflowStepState
        {
            StepId = record.Id,
            NodeId = record.NodeId,
            NodeType = record.NodeType,
            Status = ParseStepStatus(record.Status),
            Attempt = record.Attempt < 1 ? 1 : record.Attempt,
            IdempotencyKey = record.IdempotencyKey,
            Input = ParseNullableJson(record.InputJson),
            Output = ParseNullableJson(record.OutputJson),
            ErrorMessage = record.ErrorMessage,
            NextRetryAt = record.NextRetryAt,
            AssignedRoles = record.AssignedRoles ?? Array.Empty<string>(),
            FormKey = record.FormKey,
            FormVersion = record.FormVersion,
            StartedAt = record.StartedAt,
            CompletedAt = record.CompletedAt
        };
    }

    public static WorkflowStepRecord ToStepRecord(
        WorkflowStepState step,
        Guid runId,
        Guid tenantId)
    {
        ArgumentNullException.ThrowIfNull(step);

        return new WorkflowStepRecord(
            step.StepId == Guid.Empty ? Guid.NewGuid() : step.StepId,
            tenantId,
            runId,
            step.NodeId,
            step.NodeType,
            step.Status.ToString(),
            step.Attempt < 1 ? 1 : step.Attempt,
            step.IdempotencyKey,
            ToJson(step.Input),
            ToJson(step.Output),
            step.ErrorMessage,
            step.NextRetryAt,
            step.AssignedRoles?.ToArray() ?? [],
            step.FormKey,
            step.FormVersion,
            step.StartedAt,
            step.CompletedAt);
    }

    public static string SerializeState(
        ActorContext startedBy,
        string? traceState = null,
        string? errorMessage = null)
    {
        ArgumentNullException.ThrowIfNull(startedBy);

        return JsonSerializer.Serialize(
            new PersistedRunState(startedBy, traceState, errorMessage),
            WorkflowJson.Options);
    }

    public static PersistedRunState? DeserializeState(string? stateJson)
    {
        if (string.IsNullOrWhiteSpace(stateJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<PersistedRunState>(
                stateJson,
                WorkflowJson.Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static JsonElement ParseJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    public static JsonElement? ParseNullableJson(string? json) =>
        string.IsNullOrWhiteSpace(json) ? null : ParseJson(json);

    private static IEnumerable<WorkflowStepRecord> LatestAttemptPerNode(
        IReadOnlyList<WorkflowStepRecord> steps)
    {
        return steps
            .GroupBy(step => step.NodeId, StringComparer.Ordinal)
            .Select(group => group
                .OrderByDescending(step => step.Attempt)
                .ThenByDescending(step => step.StartedAt)
                .First());
    }

    private static string? ToJson(JsonElement? element) =>
        element is null || element.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? null
            : element.Value.GetRawText();

    private static WorkflowRunStatus ParseRunStatus(string status) =>
        Enum.TryParse<WorkflowRunStatus>(status, ignoreCase: true, out var parsed)
            ? parsed
            : WorkflowRunStatus.Pending;

    private static WorkflowStepStatus ParseStepStatus(string status) =>
        Enum.TryParse<WorkflowStepStatus>(status, ignoreCase: true, out var parsed)
            ? parsed
            : WorkflowStepStatus.Pending;
}