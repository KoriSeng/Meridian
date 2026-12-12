using System.Text.Json;
using Meridian.Abstractions.Activities;

namespace Meridian.Engine;

public enum WorkflowRunStatus
{
    Pending,
    Running,
    Suspended,
    Completed,
    Failed
}

public enum WorkflowStepStatus
{
    Pending,
    Running,
    Suspended,
    Succeeded,
    Failed,
    Retrying
}

/// <summary>
/// Version-pinned in-memory run state. <see cref="Definition"/> is the
/// immutable snapshot captured at run creation.
/// </summary>
public sealed class WorkflowRunState
{
    public Guid RunId { get; init; }

    public Guid Id => RunId;

    public Guid TenantId { get; init; }

    public string DefinitionKey { get; init; } = string.Empty;

    public int DefinitionVersion { get; init; }

    public WorkflowDefinitionDocument Definition { get; init; } = null!;

    public WorkflowRunStatus Status { get; set; }

    public string? CurrentNodeId { get; set; }

    public string? CurrentNode => CurrentNodeId;

    public JsonElement Input { get; init; }

    public ActorContext StartedBy { get; init; } = null!;

    public string? TraceParent { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public string? ErrorMessage { get; set; }

    public Dictionary<string, WorkflowStepState> Steps { get; } =
        new(StringComparer.Ordinal);

    /// <summary>Nodes queued for execution, used to model converging and
    /// parallel DAG paths in order.</summary>
    public Queue<string> PendingNodes { get; } = new();

    public WorkflowStepState? GetStep(string nodeId) =>
        Steps.TryGetValue(nodeId, out var step) ? step : null;
}

public sealed class WorkflowStepState
{
    public Guid StepId { get; set; } = Guid.NewGuid();

    public Guid Id => StepId;

    public string NodeId { get; init; } = string.Empty;

    public string NodeType { get; set; } = string.Empty;

    public WorkflowStepStatus Status { get; set; }

    public int Attempt { get; set; }

    public string IdempotencyKey { get; set; } = string.Empty;

    public JsonElement? Input { get; set; }

    public JsonElement? Output { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? NextRetryAt { get; set; }

    public IReadOnlyList<string> AssignedRoles { get; set; } =
        Array.Empty<string>();

    public string? FormKey { get; set; }

    public int? FormVersion { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }
}

public sealed record WorkflowAuditEvent(
    Guid Id,
    Guid TenantId,
    Guid RunId,
    string EventType,
    string ActorSubject,
    IReadOnlyList<string> ActorRoles,
    string? TraceParent,
    JsonElement Payload,
    DateTimeOffset CreatedAt)
{
    public JsonElement PayloadJson => Payload;
}

public static class WorkflowAuditEventTypes
{
    public const string RunCreated = "RunCreated";
    public const string RunCompleted = "RunCompleted";
    public const string RunFailed = "RunFailed";
    public const string StepStarted = "StepStarted";
    public const string StepSucceeded = "StepSucceeded";
    public const string StepSuspended = "StepSuspended";
    public const string StepFailed = "StepFailed";
    public const string StepRetrying = "StepRetrying";
    public const string FormSubmitted = "FormSubmitted";
    public const string ExpressionEvaluated = "ExpressionEvaluated";
    public const string EdgeEvaluated = "EdgeEvaluated";
    public const string ActivitySucceeded = "ActivitySucceeded";
    public const string ActivityFailed = "ActivityFailed";
    public const string ActivityRetryScheduled = "ActivityRetryScheduled";
    public const string ActivitySuspended = "ActivitySuspended";
}

/// <summary>Persistence seam for run state and append-only audit events.</summary>
public interface IWorkflowRunStore
{
    void Create(WorkflowRunState run);

    WorkflowRunState? Get(Guid runId);

    void Save(WorkflowRunState run);

    IReadOnlyList<WorkflowRunState> List();

    void AppendAudit(WorkflowAuditEvent auditEvent);

    IReadOnlyList<WorkflowAuditEvent> GetAuditEvents(Guid runId);
}

/// <summary>Thread-safe in-memory state/audit store used by the engine and
/// <c>WorkflowTestHarness</c>.</summary>
public sealed class InMemoryWorkflowRunStore : IWorkflowRunStore
{
    private readonly Dictionary<Guid, WorkflowRunState> _runs = new();
    private readonly Dictionary<Guid, List<WorkflowAuditEvent>> _audit = new();
    private readonly object _gate = new();

    public void Create(WorkflowRunState run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_gate)
        {
            if (!_runs.TryAdd(run.RunId, run))
            {
                throw new InvalidOperationException(
                    $"Run '{run.RunId}' already exists.");
            }

            _audit.TryAdd(run.RunId, new List<WorkflowAuditEvent>());
        }
    }

    public WorkflowRunState? Get(Guid runId)
    {
        lock (_gate)
        {
            return _runs.TryGetValue(runId, out var run) ? run : null;
        }
    }

    public void Save(WorkflowRunState run)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_gate)
        {
            _runs[run.RunId] = run;
        }
    }

    public IReadOnlyList<WorkflowRunState> List()
    {
        lock (_gate)
        {
            return _runs.Values.ToArray();
        }
    }

    public void AppendAudit(WorkflowAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        lock (_gate)
        {
            if (!_audit.TryGetValue(auditEvent.RunId, out var events))
            {
                events = new List<WorkflowAuditEvent>();
                _audit[auditEvent.RunId] = events;
            }

            events.Add(auditEvent);
        }
    }

    public IReadOnlyList<WorkflowAuditEvent> GetAuditEvents(Guid runId)
    {
        lock (_gate)
        {
            return _audit.TryGetValue(runId, out var events)
                ? events.ToArray()
                : Array.Empty<WorkflowAuditEvent>();
        }
    }
}