namespace Meridian.Abstractions.Messaging;

/// <summary>Stable message type and routing-key names used by the outbox.</summary>
public static class MeridianMessageTypes
{
    public const string WorkflowStepExecute = "workflow.step.execute";
}

/// <summary>
/// Transport-neutral payload written to <c>outbox_messages</c> and carried
/// over RabbitMQ when the worker should execute a single workflow node.
/// </summary>
public sealed record WorkflowStepExecuteMessage(
    Guid MessageId,
    Guid TenantId,
    Guid RunId,
    string NodeId,
    string? TraceParent = null,
    string? TraceState = null);
