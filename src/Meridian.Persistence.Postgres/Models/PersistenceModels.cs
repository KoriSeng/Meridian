namespace Meridian.Persistence.Postgres.Models;

public sealed record WorkflowDefinitionRecord(
    Guid Id,
    Guid TenantId,
    string DefinitionKey,
    int Version,
    string Status,
    string ExecutionJson,
    string CanvasJson,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt);

public sealed record WorkflowRunRecord(
    Guid Id,
    Guid TenantId,
    string DefinitionKey,
    int DefinitionVersion,
    string Status,
    string? CurrentNodeId,
    string InputJson,
    string StateJson,
    string StartedBy,
    string? TraceParent,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    int RowVersion);

public sealed record WorkflowStepRecord(
    Guid Id,
    Guid TenantId,
    Guid RunId,
    string NodeId,
    string NodeType,
    string Status,
    int Attempt,
    string IdempotencyKey,
    string? InputJson,
    string? OutputJson,
    string? ErrorMessage,
    DateTimeOffset? NextRetryAt,
    string[] AssignedRoles,
    string? FormKey,
    int? FormVersion,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt);

public sealed record FormDefinitionRecord(
    Guid Id,
    Guid TenantId,
    string FormKey,
    int Version,
    string JsonSchema,
    string UiSchema,
    string CreatedBy,
    DateTimeOffset CreatedAt);

public sealed record FormSubmissionRecord(
    Guid Id,
    Guid TenantId,
    string FormKey,
    int FormVersion,
    Guid? RunId,
    Guid? StepId,
    string DataJson,
    string SubmittedBy,
    string[] SubmittedRoles,
    DateTimeOffset CreatedAt);

public sealed record OutboxMessageRecord(
    Guid Id,
    Guid TenantId,
    string MessageType,
    string RoutingKey,
    string PayloadJson,
    string? TraceParent,
    string? TraceState,
    string Status,
    int Attempts,
    DateTimeOffset AvailableAt,
    DateTimeOffset? LockedUntil,
    string? LockedBy,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt);

public sealed record InboxProcessedRecord(
    Guid TenantId,
    Guid MessageId,
    string ConsumerName,
    DateTimeOffset ProcessedAt);

public sealed record AuditEventRecord(
    Guid Id,
    Guid TenantId,
    Guid? RunId,
    string EventType,
    string ActorSubject,
    string[] ActorRoles,
    string? TraceParent,
    string PayloadJson,
    DateTimeOffset CreatedAt);
