using System.Diagnostics;
using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Abstractions.Messaging;
using Meridian.Engine;
using Meridian.Messaging.RabbitMq;
using Meridian.Persistence.Postgres;
using Meridian.Persistence.Postgres.Repositories;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meridian.Worker;

/// <summary>
/// Handles <c>workflow.step.execute</c> deliveries. The inbox insert, engine
/// execution, workflow state, next outbox message and audit events all commit
/// in the same tenant-scoped transaction before the broker delivery is acked.
/// </summary>
public sealed class WorkflowStepConsumerService
    : IRabbitMqMessageHandler, IHostedService
{
    private const string ConsumerName = "WorkflowStepConsumer";

    private readonly ITenantDbSessionFactory _sessions;
    private readonly WorkflowRunRepository _runs;
    private readonly WorkflowDefinitionRepository _definitions;
    private readonly WorkflowStepRepository _steps;
    private readonly OutboxRepository _outbox;
    private readonly InboxRepository _inbox;
    private readonly AuditEventRepository _audit;
    private readonly IActivityRegistry _activityRegistry;
    private readonly SandboxedExpressionEvaluator _evaluator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WorkflowStepConsumerService> _logger;

    public WorkflowStepConsumerService(
        ITenantDbSessionFactory sessions,
        WorkflowRunRepository runs,
        WorkflowDefinitionRepository definitions,
        WorkflowStepRepository steps,
        OutboxRepository outbox,
        InboxRepository inbox,
        AuditEventRepository audit,
        IActivityRegistry activityRegistry,
        SandboxedExpressionEvaluator evaluator,
        TimeProvider timeProvider,
        ILogger<WorkflowStepConsumerService> logger)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(inbox);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(activityRegistry);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _sessions = sessions;
        _runs = runs;
        _definitions = definitions;
        _steps = steps;
        _outbox = outbox;
        _inbox = inbox;
        _audit = audit;
        _activityRegistry = activityRegistry;
        _evaluator = evaluator;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public async Task HandleAsync(
        RabbitMqIncomingMessage incomingMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(incomingMessage);

        WorkflowStepExecuteMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<WorkflowStepExecuteMessage>(
                incomingMessage.Body.Span,
                WorkflowJson.Options);
        }
        catch (JsonException exception)
        {
            throw new RabbitMqPermanentMessageException(
                "The workflow.step.execute payload is not valid JSON.",
                exception);
        }

        if (message is null ||
            message.MessageId == Guid.Empty ||
            message.TenantId == Guid.Empty ||
            message.RunId == Guid.Empty ||
            string.IsNullOrWhiteSpace(message.NodeId))
        {
            throw new RabbitMqPermanentMessageException(
                "The workflow.step.execute payload is missing required fields.");
        }

        var traceParent = message.TraceParent ?? incomingMessage.TraceParent;
        var traceState = message.TraceState ?? incomingMessage.TraceState;
        using var activity = StartActivity(traceParent, traceState);
        activity?.SetTag("meridian.tenant_id", message.TenantId);
        activity?.SetTag("meridian.run_id", message.RunId);
        activity?.SetTag("meridian.node_id", message.NodeId);

        await using var session = await _sessions
            .CreateAsync(message.TenantId, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var firstDelivery = await _inbox.TryMarkProcessedAsync(
                session,
                message.MessageId,
                ConsumerName,
                cancellationToken).ConfigureAwait(false);
            if (!firstDelivery)
            {
                await session.CommitAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogDebug(
                    "Skipping duplicate message {MessageId} for run {RunId}.",
                    message.MessageId,
                    message.RunId);
                return;
            }

            var runRecord = await _runs.GetByIdAsync(
                session,
                message.RunId,
                cancellationToken).ConfigureAwait(false);
            if (runRecord is null)
            {
                throw new RabbitMqPermanentMessageException(
                    $"Run '{message.RunId}' was not found.");
            }

            var definitionRecord = await _definitions.GetByKeyAndVersionAsync(
                session,
                runRecord.DefinitionKey,
                runRecord.DefinitionVersion,
                cancellationToken).ConfigureAwait(false);
            if (definitionRecord is null)
            {
                throw new RabbitMqPermanentMessageException(
                    $"Pinned workflow '{runRecord.DefinitionKey}' version " +
                    $"{runRecord.DefinitionVersion} was not found.");
            }

            var definition = WorkflowStateMapper.ToDefinitionDocument(
                definitionRecord);
            if (!definition.Execution.Nodes.ContainsKey(message.NodeId))
            {
                throw new RabbitMqPermanentMessageException(
                    $"Node '{message.NodeId}' is not part of " +
                    $"'{runRecord.DefinitionKey}' version " +
                    $"{runRecord.DefinitionVersion}.");
            }

            var stepRecords = await _steps.ListByRunAsync(
                session,
                message.RunId,
                cancellationToken).ConfigureAwait(false);
            var runState = WorkflowStateMapper.ToRunState(
                runRecord,
                definition,
                stepRecords,
                traceParent);

            var buffer = new InMemoryWorkflowRunStore();
            buffer.Create(runState);
            var engine = new WorkflowExecutionEngine(
                _activityRegistry,
                buffer,
                _timeProvider,
                _evaluator);

            await engine.ExecuteNodeSingleAsync(
                message.RunId,
                message.NodeId,
                cancellationToken).ConfigureAwait(false);

            var executed = buffer.Get(message.RunId)
                ?? throw new RabbitMqPermanentMessageException(
                    $"Run '{message.RunId}' disappeared during execution.");

            var now = _timeProvider.GetUtcNow();
            var pendingNodes = executed.PendingNodes
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var targetStep = executed.GetStep(message.NodeId);
            var isRetry = targetStep?.Status == WorkflowStepStatus.Retrying &&
                          targetStep.NextRetryAt is not null;

            string finalStatus;
            string? finalCurrentNodeId;
            DateTimeOffset? completedAt = null;

            if (isRetry)
            {
                finalStatus = "Running";
                finalCurrentNodeId = message.NodeId;
                await EnqueueStepAsync(
                    session,
                    message,
                    message.NodeId,
                    targetStep!.NextRetryAt,
                    cancellationToken).ConfigureAwait(false);
            }
            else if (pendingNodes.Length == 0)
            {
                switch (executed.Status)
                {
                    case WorkflowRunStatus.Completed:
                        finalStatus = "Completed";
                        finalCurrentNodeId = executed.CurrentNodeId;
                        completedAt = executed.CompletedAt ?? now;
                        break;
                    case WorkflowRunStatus.Failed:
                        finalStatus = "Failed";
                        finalCurrentNodeId = executed.CurrentNodeId;
                        completedAt = executed.CompletedAt ?? now;
                        break;
                    case WorkflowRunStatus.Suspended:
                        finalStatus = "Suspended";
                        finalCurrentNodeId = executed.CurrentNodeId;
                        break;
                    default:
                        finalStatus = "Completed";
                        finalCurrentNodeId = executed.CurrentNodeId;
                        completedAt = now;
                        AppendAudit(
                            buffer,
                            executed,
                            WorkflowAuditEventTypes.RunCompleted,
                            new
                            {
                                definitionKey = executed.DefinitionKey,
                                definitionVersion = executed.DefinitionVersion
                            },
                            now,
                            traceParent);
                        break;
                }
            }
            else
            {
                string? firstRunnable = null;
                string? firstHuman = null;

                foreach (var nextNodeId in pendingNodes)
                {
                    if (!definition.Execution.Nodes.TryGetValue(
                            nextNodeId,
                            out var nextNode))
                    {
                        throw new RabbitMqPermanentMessageException(
                            $"Edge target '{nextNodeId}' is not a workflow node.");
                    }

                    if (nextNode.Type == WorkflowNodeTypes.Activity ||
                        nextNode.Type == WorkflowNodeTypes.Transform)
                    {
                        firstRunnable ??= nextNodeId;
                        await EnqueueStepAsync(
                            session,
                            message,
                            nextNodeId,
                            availableAt: null,
                            cancellationToken).ConfigureAwait(false);
                    }
                    else if (nextNode.Type == WorkflowNodeTypes.HumanForm)
                    {
                        firstHuman ??= nextNodeId;
                        var suspended = SuspendNextHumanStep(
                            buffer,
                            executed,
                            nextNodeId,
                            nextNode,
                            _evaluator,
                            now,
                            traceParent);
                        if (!suspended)
                        {
                            break;
                        }
                    }
                    else
                    {
                        throw new RabbitMqPermanentMessageException(
                            $"Node '{nextNodeId}' has unsupported type " +
                            $"'{nextNode.Type}'.");
                    }
                }

                if (executed.Status == WorkflowRunStatus.Failed)
                {
                    finalStatus = "Failed";
                    finalCurrentNodeId = executed.CurrentNodeId;
                    completedAt = executed.CompletedAt ?? now;
                }
                else
                {
                    finalStatus = firstRunnable is not null ? "Running" : "Suspended";
                    finalCurrentNodeId = firstRunnable ?? firstHuman;
                }
            }

            foreach (var step in executed.Steps.Values)
            {
                var stepRecord = WorkflowStateMapper.ToStepRecord(
                    step,
                    message.RunId,
                    message.TenantId);
                await _steps.UpsertAsync(session, stepRecord, cancellationToken)
                    .ConfigureAwait(false);
            }

            var stateJson = WorkflowStateMapper.SerializeState(
                executed.StartedBy,
                traceState,
                executed.ErrorMessage);
            var updated = await _runs.UpdateStateAsync(
                session,
                message.RunId,
                runRecord.RowVersion,
                finalStatus,
                stateJson,
                finalCurrentNodeId,
                completedAt,
                cancellationToken).ConfigureAwait(false);
            if (updated is null)
            {
                throw new RabbitMqTransientMessageException(
                    $"Run '{message.RunId}' was modified concurrently; retry.");
            }

            foreach (var auditEvent in buffer.GetAuditEvents(message.RunId))
            {
                var payloadJson = auditEvent.Payload.ValueKind ==
                                  JsonValueKind.Undefined
                    ? "{}"
                    : auditEvent.Payload.GetRawText();
                await _audit.AppendAsync(
                    session,
                    message.RunId,
                    auditEvent.EventType,
                    auditEvent.ActorSubject,
                    auditEvent.ActorRoles,
                    payloadJson,
                    auditEvent.TraceParent ?? traceParent,
                    cancellationToken).ConfigureAwait(false);
            }

            await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RabbitMqMessageException)
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            await session.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new RabbitMqTransientMessageException(
                "The workflow step could not be processed.",
                exception);
        }
    }

    private async Task EnqueueStepAsync(
        ITenantDbSession session,
        WorkflowStepExecuteMessage sourceMessage,
        string nodeId,
        DateTimeOffset? availableAt,
        CancellationToken cancellationToken)
    {
        var messageId = Guid.NewGuid();
        var traceParent = Activity.Current?.Id ?? sourceMessage.TraceParent;
        var traceState = Activity.Current?.TraceStateString ??
                         sourceMessage.TraceState;
        var message = new WorkflowStepExecuteMessage(
            messageId,
            session.TenantId,
            sourceMessage.RunId,
            nodeId,
            traceParent,
            traceState);

        await _outbox.EnqueueAsync(
            session,
            MeridianMessageTypes.WorkflowStepExecute,
            MeridianMessageTypes.WorkflowStepExecute,
            JsonSerializer.Serialize(message, WorkflowJson.Options),
            traceParent,
            traceState,
            availableAt,
            cancellationToken,
            messageId).ConfigureAwait(false);
    }

    private static bool SuspendNextHumanStep(
        InMemoryWorkflowRunStore buffer,
        WorkflowRunState run,
        string nodeId,
        WorkflowNode node,
        SandboxedExpressionEvaluator evaluator,
        DateTimeOffset now,
        string? traceParent)
    {
        if (!run.Steps.TryGetValue(nodeId, out var step))
        {
            step = new WorkflowStepState
            {
                NodeId = nodeId,
                NodeType = WorkflowNodeTypes.HumanForm,
                Attempt = 1,
                IdempotencyKey = $"{run.RunId}:{nodeId}:1"
            };
            run.Steps[nodeId] = step;
        }

        step.NodeType = WorkflowNodeTypes.HumanForm;
        step.Status = WorkflowStepStatus.Suspended;
        step.AssignedRoles = node.AssigneeRolesOrEmpty.ToArray();
        step.FormKey = node.FormKey;
        step.FormVersion = node.FormVersion;
        step.StartedAt ??= now;
        step.CompletedAt = null;
        step.ErrorMessage = null;
        if (step.Attempt < 1)
        {
            step.Attempt = 1;
        }

        if (string.IsNullOrWhiteSpace(step.IdempotencyKey))
        {
            step.IdempotencyKey = $"{run.RunId}:{nodeId}:{step.Attempt}";
        }

        AppendAudit(
            buffer,
            run,
            WorkflowAuditEventTypes.StepStarted,
            new { nodeId, nodeType = WorkflowNodeTypes.HumanForm, attempt = step.Attempt },
            now,
            traceParent);

        if (node.InputMapOrEmpty.Count > 0)
        {
            try
            {
                var context =
                    WorkflowExecutionEngine.BuildExpressionContext(run);
                var prefill = evaluator.EvaluateInputMap(
                    node.InputMapOrEmpty,
                    context);
                step.Input = prefill;
                AppendAudit(
                    buffer,
                    run,
                    WorkflowAuditEventTypes.ExpressionEvaluated,
                    new
                    {
                        nodeId,
                        kind = "prefillInputMap",
                        expressions = node.InputMapOrEmpty,
                        result = prefill
                    },
                    now,
                    traceParent);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException)
            {
                var message =
                    $"inputMap evaluation failed for node '{nodeId}': " +
                    exception.Message;
                step.Status = WorkflowStepStatus.Failed;
                step.ErrorMessage = message;
                step.CompletedAt = now;
                step.NextRetryAt = null;
                run.Status = WorkflowRunStatus.Failed;
                run.ErrorMessage = message;
                run.CurrentNodeId = nodeId;
                run.CompletedAt = now;
                run.UpdatedAt = now;
                AppendAudit(
                    buffer,
                    run,
                    WorkflowAuditEventTypes.StepFailed,
                    new { nodeId, attempt = step.Attempt, error = message },
                    now,
                    traceParent);
                AppendAudit(
                    buffer,
                    run,
                    WorkflowAuditEventTypes.RunFailed,
                    new
                    {
                        run.DefinitionKey,
                        run.DefinitionVersion,
                        error = message
                    },
                    now,
                    traceParent);
                return false;
            }
        }

        AppendAudit(
            buffer,
            run,
            WorkflowAuditEventTypes.StepSuspended,
            new
            {
                nodeId,
                formKey = node.FormKey,
                formVersion = node.FormVersion,
                assignedRoles = node.AssigneeRolesOrEmpty
            },
            now,
            traceParent);
        return true;
    }

    private static void AppendAudit(
        InMemoryWorkflowRunStore buffer,
        WorkflowRunState run,
        string eventType,
        object payload,
        DateTimeOffset now,
        string? traceParent)
    {
        var element = payload as JsonElement?
            ?? WorkflowJson.ToElement(payload);
        buffer.AppendAudit(new WorkflowAuditEvent(
            Guid.NewGuid(),
            run.TenantId,
            run.RunId,
            eventType,
            run.StartedBy.Subject,
            run.StartedBy.Roles.ToArray(),
            traceParent ?? run.TraceParent,
            element,
            now));
    }

    private static Activity? StartActivity(
        string? traceParent,
        string? traceState)
    {
        if (!string.IsNullOrWhiteSpace(traceParent) &&
            System.Diagnostics.ActivityContext.TryParse(
                traceParent,
                traceState,
                isRemote: true,
                out var parent))
        {
            return WorkerTelemetry.ActivitySource.StartActivity(
                "workflow.step.execute",
                ActivityKind.Consumer,
                parent);
        }

        return WorkerTelemetry.ActivitySource.StartActivity(
            "workflow.step.execute",
            ActivityKind.Consumer);
    }
}
