using System.Text.Json;
using System.Text.Json.Nodes;
using Meridian.Abstractions.Activities;

namespace Meridian.Engine;

/// <summary>
/// Lean JSON DAG runner. It is deliberately unaware of the canvas, of
/// persistence details, and of transport; those concerns are supplied through
/// <see cref="IWorkflowRunStore"/> and <see cref="IActivityRegistry"/>.
/// </summary>
public sealed class WorkflowExecutionEngine
{
    private readonly IActivityRegistry? _activityRegistry;
    private readonly IWorkflowRunStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly SandboxedExpressionEvaluator _evaluator;

    public WorkflowExecutionEngine(
        IActivityRegistry? activityRegistry = null,
        IWorkflowRunStore? store = null,
        TimeProvider? timeProvider = null,
        SandboxedExpressionEvaluator? expressionEvaluator = null)
    {
        _activityRegistry = activityRegistry;
        _store = store ?? new InMemoryWorkflowRunStore();
        _timeProvider = timeProvider ?? TimeProvider.System;
        _evaluator = expressionEvaluator ?? new SandboxedExpressionEvaluator();
    }

    public IWorkflowRunStore Store => _store;

    public TimeProvider TimeProvider => _timeProvider;

    /// <summary>
    /// Creates a version-pinned run, emits <c>RunCreated</c>, schedules the
    /// entry node and advances until the run suspends, retries, completes or
    /// fails.
    /// </summary>
    public async Task<WorkflowRunState> StartRunAsync(
        WorkflowDefinitionDocument definition,
        JsonElement input,
        ActorContext actor,
        Guid tenantId,
        string? traceParent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(actor);
        WorkflowDagValidator.EnsureValid(definition);

        var now = _timeProvider.GetUtcNow();
        var run = new WorkflowRunState
        {
            RunId = Guid.NewGuid(),
            TenantId = tenantId,
            DefinitionKey = definition.DefinitionKey,
            DefinitionVersion = definition.Version,
            Definition = definition,
            Status = WorkflowRunStatus.Pending,
            Input = NormalizeInput(input),
            StartedBy = actor,
            TraceParent = traceParent,
            CreatedAt = now,
            UpdatedAt = now
        };
        run.PendingNodes.Enqueue(definition.Execution.EntryNodeId);

        _store.Create(run);
        AppendAudit(
            run,
            actor,
            WorkflowAuditEventTypes.RunCreated,
            new
            {
                definitionKey = definition.DefinitionKey,
                definitionVersion = definition.Version,
                entryNodeId = definition.Execution.EntryNodeId
            });

        run.Status = WorkflowRunStatus.Running;
        Touch(run);
        await DrainInternalAsync(run, cancellationToken).ConfigureAwait(false);
        _store.Save(run);
        return run;
    }

    /// <summary>
    /// Executes a specific node. Repeated calls for an already-succeeded node
    /// are no-ops, which makes worker retries idempotent at the node level.
    /// </summary>
    public async Task<WorkflowRunState> ExecuteNodeAsync(
        Guid runId,
        string nodeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var run = GetRunOrThrow(runId);
        var node = GetNode(run, nodeId);

        if (run.Status is WorkflowRunStatus.Completed or WorkflowRunStatus.Failed)
        {
            return run;
        }

        if (run.Status == WorkflowRunStatus.Suspended)
        {
            var suspended = run.GetStep(nodeId);
            if (suspended?.Status == WorkflowStepStatus.Suspended)
            {
                return run;
            }

            throw new InvalidOperationException(
                $"Run '{runId}' is suspended at node '{run.CurrentNodeId}' " +
                "and cannot execute another node until it is resumed.");
        }

        var existing = run.GetStep(nodeId);
        if (existing?.Status == WorkflowStepStatus.Succeeded)
        {
            return run;
        }

        if (existing?.Status == WorkflowStepStatus.Retrying &&
            existing.NextRetryAt > _timeProvider.GetUtcNow())
        {
            return run;
        }

        if (run.Status == WorkflowRunStatus.Pending)
        {
            run.Status = WorkflowRunStatus.Running;
        }

        run.CurrentNodeId = nodeId;
        RemovePendingNode(run, nodeId);
        await ExecuteNodeCoreAsync(run, node, nodeId, cancellationToken)
            .ConfigureAwait(false);
        await DrainInternalAsync(run, cancellationToken).ConfigureAwait(false);
        _store.Save(run);
        return run;
    }

    /// <summary>
    /// Executes exactly one node without draining the queue of subsequent
    /// nodes. This is the transport-friendly counterpart to
    /// <see cref="ExecuteNodeAsync"/>: callers such as the RabbitMQ worker can
    /// inspect <see cref="WorkflowRunState.PendingNodes"/> afterwards and decide
    /// whether to enqueue the next activity or suspend on a human form.
    /// </summary>
    public async Task<WorkflowRunState> ExecuteNodeSingleAsync(
        Guid runId,
        string nodeId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        var run = GetRunOrThrow(runId);
        var node = GetNode(run, nodeId);

        if (run.Status is WorkflowRunStatus.Completed or WorkflowRunStatus.Failed)
        {
            return run;
        }

        if (run.Status == WorkflowRunStatus.Suspended)
        {
            var suspended = run.GetStep(nodeId);
            if (suspended?.Status == WorkflowStepStatus.Suspended)
            {
                return run;
            }

            throw new InvalidOperationException(
                $"Run '{runId}' is suspended at node '{run.CurrentNodeId}' " +
                "and cannot execute another node until it is resumed.");
        }

        var existing = run.GetStep(nodeId);
        if (existing?.Status == WorkflowStepStatus.Succeeded)
        {
            return run;
        }

        if (run.Status == WorkflowRunStatus.Pending)
        {
            run.Status = WorkflowRunStatus.Running;
        }

        run.CurrentNodeId = nodeId;
        RemovePendingNode(run, nodeId);
        await ExecuteNodeCoreAsync(run, node, nodeId, cancellationToken)
            .ConfigureAwait(false);
        _store.Save(run);
        return run;
    }

    /// <summary>
    /// Processes queued nodes and due retries until the run suspends, reaches
    /// a terminal state, or has no due work.
    /// </summary>
    public async Task<WorkflowRunState> DrainAsync(
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        var run = GetRunOrThrow(runId);
        if (run.Status == WorkflowRunStatus.Pending)
        {
            run.Status = WorkflowRunStatus.Running;
        }

        if (run.Status == WorkflowRunStatus.Running)
        {
            await DrainInternalAsync(run, cancellationToken).ConfigureAwait(false);
            _store.Save(run);
        }

        return run;
    }

    /// <summary>
    /// Resumes a suspended <c>human.form</c> node, enforcing assignee roles
    /// and feeding the submitted data into <c>steps[nodeId].output</c>.
    /// </summary>
    public async Task<WorkflowRunState> ResumeHumanFormAsync(
        Guid runId,
        string nodeId,
        JsonElement formOutput,
        ActorContext actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentNullException.ThrowIfNull(actor);

        var run = GetRunOrThrow(runId);
        if (run.Status != WorkflowRunStatus.Suspended)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is not suspended; its status is {run.Status}.\n" +
                "Only a suspended human.form node can be resumed.");
        }

        if (!string.Equals(run.CurrentNodeId, nodeId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is suspended at '{run.CurrentNodeId}', not '{nodeId}'.");
        }

        var node = GetNode(run, nodeId);
        if (node.Type != WorkflowNodeTypes.HumanForm)
        {
            throw new InvalidOperationException(
                $"Node '{nodeId}' is a '{node.Type}' node, not a human.form node.");
        }

        var step = run.GetStep(nodeId)
            ?? throw new InvalidOperationException(
                $"Run '{runId}' has no step state for node '{nodeId}'.");
        if (step.Status != WorkflowStepStatus.Suspended ||
            step.NodeType != WorkflowNodeTypes.HumanForm)
        {
            throw new InvalidOperationException(
                $"Step '{nodeId}' is not a suspended human.form step.");
        }

        var requiredRoles = node.AssigneeRolesOrEmpty;
        if (requiredRoles.Count > 0 && !HasAnyRole(actor, requiredRoles))
        {
            throw new UnauthorizedAccessException(
                $"Actor '{actor.Subject}' does not hold any of the roles " +
                $"required by node '{nodeId}': {string.Join(", ", requiredRoles)}.");
        }

        var now = _timeProvider.GetUtcNow();
        step.Output = formOutput;
        step.Status = WorkflowStepStatus.Succeeded;
        step.ErrorMessage = null;
        step.CompletedAt = now;
        run.Status = WorkflowRunStatus.Running;
        run.CurrentNodeId = nodeId;
        Touch(run);

        AppendAudit(
            run,
            actor,
            WorkflowAuditEventTypes.FormSubmitted,
            new
            {
                nodeId,
                actor = actor.Subject,
                roles = actor.Roles,
                output = formOutput
            });
        AppendAudit(
            run,
            actor,
            WorkflowAuditEventTypes.StepSucceeded,
            new { nodeId, attempt = step.Attempt, output = formOutput });

        AdvanceFromNode(run, node, nodeId, actor);
        await DrainInternalAsync(run, cancellationToken).ConfigureAwait(false);
        _store.Save(run);
        return run;
    }

    public WorkflowRunState GetRunOrThrow(Guid runId) =>
        _store.Get(runId)
        ?? throw new KeyNotFoundException($"Workflow run '{runId}' was not found.");

    // Synchronous-looking aliases keep the engine convenient for hosts that
    // prefer the terminology used in the design document.
    public Task<WorkflowRunState> StartRun(
        WorkflowDefinitionDocument definition,
        JsonElement input,
        ActorContext actor,
        Guid tenantId,
        string? traceParent = null,
        CancellationToken cancellationToken = default) =>
        StartRunAsync(definition, input, actor, tenantId, traceParent, cancellationToken);

    public Task<WorkflowRunState> ExecuteNode(
        Guid runId,
        string nodeId,
        CancellationToken cancellationToken = default) =>
        ExecuteNodeAsync(runId, nodeId, cancellationToken);

    public Task<WorkflowRunState> ResumeHumanForm(
        Guid runId,
        string nodeId,
        JsonElement formOutput,
        ActorContext actor,
        CancellationToken cancellationToken = default) =>
        ResumeHumanFormAsync(runId, nodeId, formOutput, actor, cancellationToken);

    public Task<WorkflowRunState> StartRunAsync(
        WorkflowDefinitionDocument definition,
        JsonElement input,
        Guid tenantId,
        ActorContext actor,
        string? traceParent = null,
        CancellationToken cancellationToken = default) =>
        StartRunAsync(definition, input, actor, tenantId, traceParent, cancellationToken);

    public Task<WorkflowRunState> ResumeHumanFormAsync(
        Guid runId,
        string nodeId,
        ActorContext actor,
        JsonElement formOutput,
        CancellationToken cancellationToken = default) =>
        ResumeHumanFormAsync(runId, nodeId, formOutput, actor, cancellationToken);

    private async Task DrainInternalAsync(
        WorkflowRunState run,
        CancellationToken cancellationToken)
    {
        while (run.Status == WorkflowRunStatus.Running && run.PendingNodes.Count > 0)
        {
            var nextNodeId = run.PendingNodes.Peek();
            var existing = run.GetStep(nextNodeId);
            if (existing is not null)
            {
                if (existing.Status == WorkflowStepStatus.Succeeded)
                {
                    run.PendingNodes.Dequeue();
                    continue;
                }

                if (existing.Status == WorkflowStepStatus.Suspended)
                {
                    break;
                }

                if (existing.Status == WorkflowStepStatus.Retrying &&
                    existing.NextRetryAt > _timeProvider.GetUtcNow())
                {
                    break;
                }
            }

            run.PendingNodes.Dequeue();
            var node = GetNode(run, nextNodeId);
            run.CurrentNodeId = nextNodeId;
            await ExecuteNodeCoreAsync(run, node, nextNodeId, cancellationToken)
                .ConfigureAwait(false);
        }

        if (run.Status == WorkflowRunStatus.Running && run.PendingNodes.Count == 0)
        {
            CompleteRun(run);
        }

        Touch(run);
    }

    private async Task ExecuteNodeCoreAsync(
        WorkflowRunState run,
        WorkflowNode node,
        string nodeId,
        CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        var step = GetOrCreateStep(run, node, nodeId);

        if (step.Status == WorkflowStepStatus.Retrying)
        {
            step.Attempt += 1;
            // A new attempt is a distinct row in workflow_steps (the table is
            // unique on tenant/run/node/attempt), so it needs a fresh id.
            step.StepId = Guid.NewGuid();
            step.NextRetryAt = null;
            step.CompletedAt = null;
        }

        step.Status = WorkflowStepStatus.Running;
        step.StartedAt = now;
        step.ErrorMessage = null;
        step.IdempotencyKey = BuildIdempotencyKey(run.RunId, nodeId, step.Attempt);
        run.Status = WorkflowRunStatus.Running;
        run.CurrentNodeId = nodeId;
        Touch(run);

        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.StepStarted,
            new { nodeId, nodeType = node.Type, attempt = step.Attempt });

        if (node.Type == WorkflowNodeTypes.HumanForm)
        {
            if (node.InputMapOrEmpty.Count > 0)
            {
                if (!TryEvaluateMap(
                        run,
                        step,
                        node.InputMapOrEmpty,
                        "prefillInputMap",
                        $"inputMap evaluation failed for node '{nodeId}'",
                        out var prefill))
                {
                    return;
                }

                step.Input = prefill;
            }

            SuspendForHumanForm(run, step, node);
            return;
        }

        if (node.Type == WorkflowNodeTypes.Transform)
        {
            if (!TryEvaluateMap(
                    run,
                    step,
                    node.OutputMapOrEmpty,
                    "transform",
                    $"outputMap evaluation failed for node '{nodeId}'",
                    out var transformed))
            {
                return;
            }

            step.Input = run.Input;
            step.Output = transformed;
            step.Status = WorkflowStepStatus.Succeeded;
            step.CompletedAt = _timeProvider.GetUtcNow();
            step.ErrorMessage = null;
            run.Status = WorkflowRunStatus.Running;
            Touch(run);
            AppendAudit(
                run,
                run.StartedBy,
                WorkflowAuditEventTypes.StepSucceeded,
                new { nodeId, attempt = step.Attempt, output = transformed });
            AdvanceFromNode(run, node, nodeId, run.StartedBy);
            return;
        }

        if (node.Type != WorkflowNodeTypes.Activity)
        {
            FailRun(run, step, $"Node '{nodeId}' has unsupported type '{node.Type}'.");
            return;
        }

        var activityInput = run.Input;
        if (node.InputMapOrEmpty.Count > 0)
        {
            if (!TryEvaluateMap(
                    run,
                    step,
                    node.InputMapOrEmpty,
                    "inputMap",
                    $"inputMap evaluation failed for node '{nodeId}'",
                    out activityInput))
            {
                return;
            }
        }

        step.Input = activityInput;
        var activityContext = new ActivityContext(
            run.TenantId,
            run.StartedBy,
            run.RunId,
            nodeId,
            step.IdempotencyKey,
            step.Attempt,
            run.TraceParent);

        ActivityResult activityResult;
        try
        {
            if (_activityRegistry is null)
            {
                throw new InvalidOperationException(
                    "No activity registry is configured for this engine.");
            }

            if (string.IsNullOrWhiteSpace(node.ActivityKey))
            {
                throw new InvalidOperationException(
                    $"activity node '{nodeId}' has no activityKey.");
            }

            var activity = _activityRegistry.Resolve(node.ActivityKey);
            activityResult = await activity
                .ExecuteRawAsync(activityInput, activityContext, cancellationToken)
                .ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(activityResult);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            HandleUnhandledActivityFailure(run, step, node, exception);
            return;
        }

        switch (activityResult.Status)
        {
            case ActivityResultStatus.Succeeded:
                step.Output = activityResult.Output;
                step.Status = WorkflowStepStatus.Succeeded;
                step.CompletedAt = _timeProvider.GetUtcNow();
                step.ErrorMessage = null;
                run.Status = WorkflowRunStatus.Running;
                Touch(run);
                AppendAudit(
                    run,
                    run.StartedBy,
                    WorkflowAuditEventTypes.ActivitySucceeded,
                    new
                    {
                        nodeId,
                        activityKey = node.ActivityKey,
                        attempt = step.Attempt,
                        output = activityResult.Output
                    });
                AppendAudit(
                    run,
                    run.StartedBy,
                    WorkflowAuditEventTypes.StepSucceeded,
                    new { nodeId, attempt = step.Attempt, output = activityResult.Output });
                AdvanceFromNode(run, node, nodeId, run.StartedBy);
                break;

            case ActivityResultStatus.Suspend:
                step.Status = WorkflowStepStatus.Suspended;
                step.ErrorMessage = activityResult.Message;
                run.Status = WorkflowRunStatus.Suspended;
                run.CurrentNodeId = nodeId;
                Touch(run);
                AppendAudit(
                    run,
                    run.StartedBy,
                    WorkflowAuditEventTypes.ActivitySuspended,
                    new { nodeId, reason = activityResult.Message });
                AppendAudit(
                    run,
                    run.StartedBy,
                    WorkflowAuditEventTypes.StepSuspended,
                    new { nodeId, reason = activityResult.Message });
                break;

            case ActivityResultStatus.RetryAfter:
                if (TryScheduleRetry(
                        run,
                        step,
                        node,
                        activityResult.RetryDelay,
                        activityResult.Message))
                {
                    AppendAudit(
                        run,
                        run.StartedBy,
                        WorkflowAuditEventTypes.ActivityRetryScheduled,
                        new
                        {
                            nodeId,
                            attempt = step.Attempt,
                            nextRetryAt = step.NextRetryAt,
                            reason = activityResult.Message
                        });
                }

                break;

            case ActivityResultStatus.Fail:
                FailRun(
                    run,
                    step,
                    activityResult.Message ?? "Activity failed.");
                AppendAudit(
                    run,
                    run.StartedBy,
                    WorkflowAuditEventTypes.ActivityFailed,
                    new
                    {
                        nodeId,
                        activityKey = node.ActivityKey,
                        attempt = step.Attempt,
                        error = activityResult.Message
                    });
                break;

            default:
                FailRun(
                    run,
                    step,
                    $"Activity returned unsupported status '{activityResult.Status}'.");
                break;
        }

        Touch(run);
    }

    private bool TryEvaluateMap(
        WorkflowRunState run,
        WorkflowStepState step,
        IReadOnlyDictionary<string, string> map,
        string kind,
        string failurePrefix,
        out JsonElement evaluated)
    {
        try
        {
            var context = BuildExpressionContext(run);
            evaluated = _evaluator.EvaluateInputMap(map, context);
            AppendAudit(
                run,
                run.StartedBy,
                WorkflowAuditEventTypes.ExpressionEvaluated,
                new
                {
                    nodeId = step.NodeId,
                    kind,
                    expressions = map,
                    result = evaluated
                });
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            evaluated = default;
            FailRun(run, step, $"{failurePrefix}: {exception.Message}");
            return false;
        }
    }

    private void SuspendForHumanForm(
        WorkflowRunState run,
        WorkflowStepState step,
        WorkflowNode node)
    {
        step.Status = WorkflowStepStatus.Suspended;
        step.AssignedRoles = node.AssigneeRolesOrEmpty.ToArray();
        step.FormKey = node.FormKey;
        step.FormVersion = node.FormVersion;
        step.CompletedAt = null;
        run.Status = WorkflowRunStatus.Suspended;
        run.CurrentNodeId = step.NodeId;
        Touch(run);

        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.StepSuspended,
            new
            {
                nodeId = step.NodeId,
                formKey = node.FormKey,
                formVersion = node.FormVersion,
                assignedRoles = node.AssigneeRolesOrEmpty
            });
    }

    private void HandleUnhandledActivityFailure(
        WorkflowRunState run,
        WorkflowStepState step,
        WorkflowNode node,
        Exception exception)
    {
        var retry = node.Retry;
        if (retry is not null &&
            retry.MaxAttempts > 1 &&
            step.Attempt < retry.MaxAttempts)
        {
            ScheduleRetry(
                run,
                step,
                TimeSpan.FromSeconds(retry.BackoffSeconds),
                exception.Message);
            AppendAudit(
                run,
                run.StartedBy,
                WorkflowAuditEventTypes.ActivityRetryScheduled,
                new
                {
                    nodeId = step.NodeId,
                    attempt = step.Attempt,
                    nextRetryAt = step.NextRetryAt,
                    error = exception.Message
                });
            return;
        }

        FailRun(run, step, exception.Message);
        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.ActivityFailed,
            new
            {
                nodeId = step.NodeId,
                activityKey = node.ActivityKey,
                attempt = step.Attempt,
                error = exception.Message
            });
    }

    private bool TryScheduleRetry(
        WorkflowRunState run,
        WorkflowStepState step,
        WorkflowNode node,
        TimeSpan? explicitDelay,
        string? reason)
    {
        var retry = node.Retry;
        if (retry is null || step.Attempt >= retry.MaxAttempts)
        {
            FailRun(
                run,
                step,
                reason ?? "Activity requested a retry but no attempts remain.");
            return false;
        }

        var delay = explicitDelay ?? TimeSpan.FromSeconds(retry.BackoffSeconds);
        ScheduleRetry(run, step, delay, reason);
        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.StepRetrying,
            new
            {
                nodeId = step.NodeId,
                attempt = step.Attempt,
                nextRetryAt = step.NextRetryAt,
                delay,
                reason
            });
        return true;
    }

    private void ScheduleRetry(
        WorkflowRunState run,
        WorkflowStepState step,
        TimeSpan delay,
        string? reason)
    {
        var now = _timeProvider.GetUtcNow();
        step.Status = WorkflowStepStatus.Retrying;
        step.ErrorMessage = reason;
        step.NextRetryAt = now + delay;
        step.CompletedAt = null;
        run.Status = WorkflowRunStatus.Running;
        run.CurrentNodeId = step.NodeId;
        Touch(run);
        run.PendingNodes.Enqueue(step.NodeId);
    }

    private void AdvanceFromNode(
        WorkflowRunState run,
        WorkflowNode node,
        string nodeId,
        ActorContext actor)
    {
        var outgoing = (run.Definition.Execution.Edges
            ?? Array.Empty<WorkflowEdge>())
            .Where(edge => string.Equals(edge.From, nodeId, StringComparison.Ordinal))
            .ToArray();
        if (outgoing.Length == 0)
        {
            return;
        }

        var context = BuildExpressionContext(run);
        foreach (var edge in outgoing)
        {
            bool matches;
            try
            {
                matches = string.IsNullOrWhiteSpace(edge.When)
                    ? true
                    : _evaluator.EvaluateCondition(edge.When, context);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AppendAudit(
                    run,
                    actor,
                    WorkflowAuditEventTypes.EdgeEvaluated,
                    new
                    {
                        from = edge.From,
                        to = edge.To,
                        when = edge.When,
                        error = exception.Message
                    });
                FailRun(
                    run,
                    run.GetStep(nodeId)!,
                    $"Edge condition '{edge.When}' failed: {exception.Message}");
                return;
            }

            AppendAudit(
                run,
                actor,
                WorkflowAuditEventTypes.EdgeEvaluated,
                new
                {
                    from = edge.From,
                    to = edge.To,
                    when = edge.When,
                    matched = matches
                });

            if (matches)
            {
                run.PendingNodes.Enqueue(edge.To);
            }
        }
    }

    public static ExpressionContext BuildExpressionContext(WorkflowRunState run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var steps = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (nodeId, step) in run.Steps)
        {
            var stepObject = new JsonObject
            {
                ["nodeId"] = nodeId,
                ["status"] = step.Status.ToString(),
                ["attempt"] = step.Attempt,
                ["input"] = ToNode(step.Input),
                ["output"] = ToNode(step.Output)
            };
            steps[nodeId] = JsonSerializer.SerializeToElement(
                stepObject,
                WorkflowJson.Options);
        }

        return new ExpressionContext(
            run.Input,
            steps,
            run.StartedBy,
            run.TenantId);
    }

    private static JsonNode? ToNode(JsonElement? element) =>
        element.HasValue
            ? JsonNode.Parse(element.Value.GetRawText())
            : null;

    private void CompleteRun(WorkflowRunState run)
    {
        var now = _timeProvider.GetUtcNow();
        run.Status = WorkflowRunStatus.Completed;
        run.CompletedAt = now;
        Touch(run);
        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.RunCompleted,
            new { run.DefinitionKey, run.DefinitionVersion });
    }

    private void FailRun(
        WorkflowRunState run,
        WorkflowStepState step,
        string message)
    {
        var now = _timeProvider.GetUtcNow();
        step.Status = WorkflowStepStatus.Failed;
        step.ErrorMessage = message;
        step.CompletedAt = now;
        step.NextRetryAt = null;
        run.Status = WorkflowRunStatus.Failed;
        run.ErrorMessage = message;
        run.CurrentNodeId = step.NodeId;
        run.CompletedAt = now;
        Touch(run);
        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.StepFailed,
            new { nodeId = step.NodeId, attempt = step.Attempt, error = message });
        AppendAudit(
            run,
            run.StartedBy,
            WorkflowAuditEventTypes.RunFailed,
            new { run.DefinitionKey, run.DefinitionVersion, error = message });
    }

    private static WorkflowStepState GetOrCreateStep(
        WorkflowRunState run,
        WorkflowNode node,
        string nodeId)
    {
        if (!run.Steps.TryGetValue(nodeId, out var step))
        {
            step = new WorkflowStepState
            {
                NodeId = nodeId,
                NodeType = node.Type,
                Status = WorkflowStepStatus.Pending,
                Attempt = 1
            };
            run.Steps[nodeId] = step;
        }
        else
        {
            step.NodeType = node.Type;
            if (step.Attempt < 1)
            {
                step.Attempt = 1;
            }
        }

        return step;
    }

    private static WorkflowNode GetNode(WorkflowRunState run, string nodeId)
    {
        if (!run.Definition.Execution.Nodes.TryGetValue(nodeId, out var node) ||
            node is null)
        {
            throw new KeyNotFoundException(
                $"Node '{nodeId}' does not exist in definition " +
                $"'{run.DefinitionKey}' version {run.DefinitionVersion}.");
        }

        return node;
    }

    private static void RemovePendingNode(WorkflowRunState run, string nodeId)
    {
        if (run.PendingNodes.Count == 0)
        {
            return;
        }

        var kept = run.PendingNodes.Where(id =>
            !string.Equals(id, nodeId, StringComparison.Ordinal)).ToArray();
        run.PendingNodes.Clear();
        foreach (var id in kept)
        {
            run.PendingNodes.Enqueue(id);
        }
    }

    private static bool HasAnyRole(
        ActorContext actor,
        IReadOnlyList<string> requiredRoles)
    {
        foreach (var required in requiredRoles)
        {
            foreach (var role in actor.Roles)
            {
                if (string.Equals(required, role, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string BuildIdempotencyKey(
        Guid runId,
        string nodeId,
        int attempt) => $"{runId}:{nodeId}:{attempt}";

    private static JsonElement NormalizeInput(JsonElement input) =>
        input.ValueKind == JsonValueKind.Undefined
            ? JsonDocument.Parse("{}").RootElement.Clone()
            : input.Clone();

    private void Touch(WorkflowRunState run) =>
        run.UpdatedAt = _timeProvider.GetUtcNow();

    private void AppendAudit(
        WorkflowRunState run,
        ActorContext actor,
        string eventType,
        object payload)
    {
        var element = payload as JsonElement? ?? WorkflowJson.ToElement(payload);
        _store.AppendAudit(new WorkflowAuditEvent(
            Guid.NewGuid(),
            run.TenantId,
            run.RunId,
            eventType,
            actor.Subject,
            actor.Roles.ToArray(),
            run.TraceParent,
            element,
            _timeProvider.GetUtcNow()));
    }
}