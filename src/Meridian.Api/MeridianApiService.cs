using System.Diagnostics;
using System.Text.Json;
using Meridian.Abstractions.Activities;
using Meridian.Abstractions.Messaging;
using Meridian.Auth.Oidc;
using Meridian.Engine;
using Meridian.Forms;
using Meridian.Persistence.Postgres;
using Meridian.Persistence.Postgres.Models;
using Meridian.Persistence.Postgres.Repositories;

namespace Meridian.Api;

/// <summary>
/// Implements the Meridian HTTP use cases. All tenant and actor data comes
/// from <see cref="ICurrentActorAccessor"/>; persistence is always scoped
/// through <see cref="ITenantDbSession"/>.
/// </summary>
public sealed class MeridianApiService
{
    private readonly ITenantDbSessionFactory _sessions;
    private readonly WorkflowDefinitionRepository _definitions;
    private readonly WorkflowRunRepository _runs;
    private readonly WorkflowStepRepository _steps;
    private readonly FormDefinitionRepository _formDefinitions;
    private readonly FormSubmissionRepository _submissions;
    private readonly OutboxRepository _outbox;
    private readonly AuditEventRepository _audit;
    private readonly FormEngine _formEngine;
    private readonly SandboxedExpressionEvaluator _evaluator;
    private readonly TimeProvider _timeProvider;

    public MeridianApiService(
        ITenantDbSessionFactory sessions,
        WorkflowDefinitionRepository definitions,
        WorkflowRunRepository runs,
        WorkflowStepRepository steps,
        FormDefinitionRepository formDefinitions,
        FormSubmissionRepository submissions,
        OutboxRepository outbox,
        AuditEventRepository audit,
        FormEngine formEngine,
        SandboxedExpressionEvaluator evaluator,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(steps);
        ArgumentNullException.ThrowIfNull(formDefinitions);
        ArgumentNullException.ThrowIfNull(submissions);
        ArgumentNullException.ThrowIfNull(outbox);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(formEngine);
        ArgumentNullException.ThrowIfNull(evaluator);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _sessions = sessions;
        _definitions = definitions;
        _runs = runs;
        _steps = steps;
        _formDefinitions = formDefinitions;
        _submissions = submissions;
        _outbox = outbox;
        _audit = audit;
        _formEngine = formEngine;
        _evaluator = evaluator;
        _timeProvider = timeProvider;
    }

    public IResult GetActivities(IActivityRegistry activityRegistry)
    {
        ArgumentNullException.ThrowIfNull(activityRegistry);

        var descriptors = activityRegistry.Descriptors.Select(descriptor => new
        {
            key = descriptor.Key,
            displayName = descriptor.DisplayName,
            category = descriptor.Category,
            inputSchema = descriptor.InputSchema,
            outputSchema = descriptor.OutputSchema
        });

        return Results.Json(descriptors, ApiJson.Options);
    }

    public async Task<IResult> CreateWorkflowAsync(
        TenantActorContext actor,
        JsonElement body,
        CancellationToken cancellationToken)
    {
        if (!TryReadWorkflow(body, out var document, out var error))
        {
            return BadRequest("invalid_workflow", error);
        }

        var validation = WorkflowDagValidator.Validate(document);
        if (!validation.IsValid)
        {
            return Results.Json(
                new
                {
                    type = "https://meridian.dev/problems/workflow-invalid",
                    title = "Workflow definition is invalid",
                    status = StatusCodes.Status400BadRequest,
                    errors = validation.Errors
                },
                ApiJson.Options,
                "application/problem+json",
                StatusCodes.Status400BadRequest);
        }

        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var existing = await _definitions.GetByKeyAndVersionAsync(
            session,
            document.DefinitionKey,
            document.Version,
            cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return Conflict(
                $"Workflow '{document.DefinitionKey}' version {document.Version} already exists.");
        }

        var record = await _definitions.CreateDraftAsync(
            session,
            document.DefinitionKey,
            document.Version,
            JsonSerializer.Serialize(document.Execution, ApiJson.Options),
            actor.Subject,
            document.Canvas.GetRawText(),
            cancellationToken).ConfigureAwait(false);

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Results.Created(
            $"/api/v1/workflows/{record.DefinitionKey}/versions/{record.Version}",
            WorkflowPayload(record));
    }

    public async Task<IResult> PublishWorkflowAsync(
        TenantActorContext actor,
        string key,
        int version,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var record = await _definitions.PublishAsync(
            session,
            key,
            version,
            cancellationToken).ConfigureAwait(false);
        if (record is null)
        {
            return NotFound(
                $"Draft workflow '{key}' version {version} was not found.");
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Results.Json(WorkflowPayload(record), ApiJson.Options);
    }

    public async Task<IResult> GetWorkflowAsync(
        TenantActorContext actor,
        string key,
        int version,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var record = await _definitions.GetByKeyAndVersionAsync(
            session,
            key,
            version,
            cancellationToken).ConfigureAwait(false);
        return record is null
            ? NotFound($"Workflow '{key}' version {version} was not found.")
            : Results.Json(WorkflowPayload(record), ApiJson.Options);
    }

    public async Task<IResult> UpsertFormAsync(
        TenantActorContext actor,
        JsonElement body,
        CancellationToken cancellationToken)
    {
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("formKey", out var formKeyElement) ||
            formKeyElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(formKeyElement.GetString()) ||
            !body.TryGetProperty("version", out var versionElement) ||
            !versionElement.TryGetInt32(out var version) ||
            version <= 0 ||
            !body.TryGetProperty("jsonSchema", out var jsonSchema))
        {
            return BadRequest(
                "invalid_form",
                "formKey, version and jsonSchema are required.");
        }

        var uiSchema = body.TryGetProperty("uiSchema", out var uiSchemaElement)
            ? uiSchemaElement
            : ApiJson.Parse("{}");

        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var record = await _formDefinitions.UpsertAsync(
            session,
            formKeyElement.GetString()!,
            version,
            jsonSchema.GetRawText(),
            uiSchema.GetRawText(),
            actor.Subject,
            cancellationToken).ConfigureAwait(false);

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Results.Json(FormPayload(record), ApiJson.Options);
    }

    public async Task<IResult> GetFormAsync(
        TenantActorContext actor,
        string key,
        int version,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var record = await _formDefinitions.GetByKeyAndVersionAsync(
            session,
            key,
            version,
            cancellationToken).ConfigureAwait(false);
        return record is null
            ? NotFound($"Form '{key}' version {version} was not found.")
            : Results.Json(FormPayload(record), ApiJson.Options);
    }

    public async Task<IResult> ListFormsAsync(
        TenantActorContext actor,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var records = await _formDefinitions
            .ListAsync(session, cancellationToken)
            .ConfigureAwait(false);
        return Results.Json(
            records.Select(FormPayload).ToArray(),
            ApiJson.Options);
    }

    public async Task<IResult> CreateRunAsync(
        TenantActorContext actor,
        JsonElement body,
        CancellationToken cancellationToken)
    {
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("definitionKey", out var keyElement) ||
            keyElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(keyElement.GetString()))
        {
            return BadRequest(
                "invalid_run",
                "definitionKey is required.");
        }

        var definitionKey = keyElement.GetString()!;
        int? requestedVersion = null;
        if (body.TryGetProperty("version", out var versionElement) &&
            versionElement.ValueKind is not JsonValueKind.Null &&
            versionElement.TryGetInt32(out var parsedVersion))
        {
            requestedVersion = parsedVersion;
        }

        var input = body.TryGetProperty("input", out var inputElement)
            ? inputElement.Clone()
            : ApiJson.Parse("{}");

        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        WorkflowDefinitionRecord? definitionRecord;
        if (requestedVersion is { } version)
        {
            definitionRecord = await _definitions.GetByKeyAndVersionAsync(
                session,
                definitionKey,
                version,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var candidates = await _definitions.ListAsync(
                session,
                definitionKey,
                cancellationToken).ConfigureAwait(false);
            definitionRecord = candidates
                .Where(candidate => string.Equals(
                    candidate.Status,
                    "Published",
                    StringComparison.Ordinal))
                .OrderByDescending(candidate => candidate.Version)
                .FirstOrDefault();
        }

        if (definitionRecord is null)
        {
            return NotFound(
                $"Published workflow '{definitionKey}' was not found.");
        }

        if (!string.Equals(
                definitionRecord.Status,
                "Published",
                StringComparison.Ordinal))
        {
            return Conflict(
                $"Workflow '{definitionKey}' version {definitionRecord.Version} " +
                "is not published.");
        }

        var definition = WorkflowStateMapper.ToDefinitionDocument(definitionRecord);
        var validation = WorkflowDagValidator.Validate(definition);
        if (!validation.IsValid)
        {
            return Conflict(
                "The published workflow definition is invalid: " +
                string.Join("; ", validation.Errors));
        }

        var entryNodeId = definition.Execution.EntryNodeId;
        var entryNode = definition.Execution.Nodes[entryNodeId];
        var traceParent = Activity.Current?.Id;
        var traceState = Activity.Current?.TraceStateString;
        var now = _timeProvider.GetUtcNow();
        var stateJson = WorkflowStateMapper.SerializeState(
            actor.Actor,
            traceState);

        var isHumanEntry = string.Equals(
            entryNode.Type,
            WorkflowNodeTypes.HumanForm,
            StringComparison.Ordinal);
        JsonElement? prefillInput = null;
        if (isHumanEntry && entryNode.InputMapOrEmpty.Count > 0)
        {
            try
            {
                var context = new ExpressionContext(
                    input,
                    new Dictionary<string, JsonElement>(StringComparer.Ordinal),
                    actor.Actor,
                    actor.TenantId);
                prefillInput = _evaluator.EvaluateInputMap(
                    entryNode.InputMapOrEmpty,
                    context);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException)
            {
                return Results.Problem(
                    title: "Form pre-fill evaluation failed",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    type: "https://meridian.dev/problems/prefill-evaluation-failed");
            }
        }

        var run = await _runs.CreateAsync(
            session,
            definition.DefinitionKey,
            definition.Version,
            input.GetRawText(),
            actor.Subject,
            traceParent,
            status: isHumanEntry ? "Suspended" : "Pending",
            currentNodeId: entryNodeId,
            cancellationToken: cancellationToken,
            stateJson: stateJson).ConfigureAwait(false);

        await AppendAuditAsync(
            session,
            run.Id,
            WorkflowAuditEventTypes.RunCreated,
            actor,
            new
            {
                definitionKey = definition.DefinitionKey,
                definitionVersion = definition.Version,
                entryNodeId
            },
            traceParent,
            cancellationToken).ConfigureAwait(false);

        if (isHumanEntry)
        {
            var step = await _steps.InsertAsync(
                session,
                run.Id,
                entryNodeId,
                WorkflowNodeTypes.HumanForm,
                "Suspended",
                attempt: 1,
                idempotencyKey: BuildIdempotencyKey(run.Id, entryNodeId, 1),
                inputJson: prefillInput?.GetRawText(),
                assignedRoles: entryNode.AssigneeRolesOrEmpty,
                formKey: entryNode.FormKey,
                formVersion: entryNode.FormVersion,
                startedAt: now,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            _ = step;

            await AppendAuditAsync(
                session,
                run.Id,
                WorkflowAuditEventTypes.StepStarted,
                actor,
                new
                {
                    nodeId = entryNodeId,
                    nodeType = WorkflowNodeTypes.HumanForm,
                    attempt = 1
                },
                traceParent,
                cancellationToken).ConfigureAwait(false);
            if (prefillInput is { } evaluatedPrefill)
            {
                await AppendAuditAsync(
                    session,
                    run.Id,
                    WorkflowAuditEventTypes.ExpressionEvaluated,
                    actor,
                    new
                    {
                        nodeId = entryNodeId,
                        kind = "prefillInputMap",
                        expressions = entryNode.InputMapOrEmpty,
                        result = evaluatedPrefill
                    },
                    traceParent,
                    cancellationToken).ConfigureAwait(false);
            }

            await AppendAuditAsync(
                session,
                run.Id,
                WorkflowAuditEventTypes.StepSuspended,
                actor,
                new
                {
                    nodeId = entryNodeId,
                    formKey = entryNode.FormKey,
                    formVersion = entryNode.FormVersion,
                    assignedRoles = entryNode.AssigneeRolesOrEmpty
                },
                traceParent,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await EnqueueStepAsync(
                session,
                run.Id,
                entryNodeId,
                traceParent,
                traceState,
                availableAt: null,
                cancellationToken).ConfigureAwait(false);
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);

        return Results.Created(
            $"/api/v1/runs/{run.Id}",
            new
            {
                runId = run.Id,
                status = run.Status,
                currentNodeId = run.CurrentNodeId,
                definitionKey = run.DefinitionKey,
                definitionVersion = run.DefinitionVersion,
                traceParent = run.TraceParent
            });
    }

    public async Task<IResult> GetRunAsync(
        TenantActorContext actor,
        Guid runId,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var run = await _runs.GetByIdAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return NotFound($"Run '{runId}' was not found.");
        }

        var steps = await _steps.ListByRunAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);

        return Results.Json(
            new
            {
                runId = run.Id,
                tenantId = run.TenantId,
                definitionKey = run.DefinitionKey,
                definitionVersion = run.DefinitionVersion,
                status = run.Status,
                currentNodeId = run.CurrentNodeId,
                input = ApiJson.Parse(run.InputJson),
                traceParent = run.TraceParent,
                createdAt = run.CreatedAt,
                updatedAt = run.UpdatedAt,
                completedAt = run.CompletedAt,
                rowVersion = run.RowVersion,
                steps = steps.Select(StepPayload).ToArray()
            },
            ApiJson.Options);
    }

    public async Task<IResult> GetRunAuditAsync(
        TenantActorContext actor,
        Guid runId,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var run = await _runs.GetByIdAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return NotFound($"Run '{runId}' was not found.");
        }

        var events = await _audit.ListByRunAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);

        return Results.Json(
            events.Select(record => new
            {
                id = record.Id,
                runId = record.RunId,
                eventType = record.EventType,
                actorSubject = record.ActorSubject,
                actorRoles = record.ActorRoles,
                traceParent = record.TraceParent,
                payload = ApiJson.Parse(record.PayloadJson),
                createdAt = record.CreatedAt
            }).ToArray(),
            ApiJson.Options);
    }

    public async Task<IResult> SubmitTaskAsync(
        TenantActorContext actor,
        Guid runId,
        string nodeId,
        JsonElement submittedPayload,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
        {
            return BadRequest("invalid_task", "nodeId is required.");
        }

        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var run = await _runs.GetByIdAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return NotFound($"Run '{runId}' was not found.");
        }

        if (!string.Equals(run.Status, "Suspended", StringComparison.Ordinal) ||
            !string.Equals(run.CurrentNodeId, nodeId, StringComparison.Ordinal))
        {
            return Conflict(
                $"Run '{runId}' is not suspended at node '{nodeId}'.");
        }

        var definitionRecord = await _definitions.GetByKeyAndVersionAsync(
            session,
            run.DefinitionKey,
            run.DefinitionVersion,
            cancellationToken).ConfigureAwait(false);
        if (definitionRecord is null)
        {
            return Conflict(
                $"Pinned workflow '{run.DefinitionKey}' version " +
                $"{run.DefinitionVersion} was not found.");
        }

        var definition = WorkflowStateMapper.ToDefinitionDocument(definitionRecord);
        if (!definition.Execution.Nodes.TryGetValue(nodeId, out var node) ||
            node.Type != WorkflowNodeTypes.HumanForm)
        {
            return Conflict($"Node '{nodeId}' is not a human.form node.");
        }

        var step = await _steps.GetByRunAndNodeAsync(
            session,
            runId,
            nodeId,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (step is null ||
            !string.Equals(step.Status, "Suspended", StringComparison.Ordinal) ||
            step.NodeType != WorkflowNodeTypes.HumanForm)
        {
            return Conflict(
                $"Run '{runId}' has no suspended human.form step for '{nodeId}'.");
        }

        var requiredRoles = node.AssigneeRolesOrEmpty;
        if (requiredRoles.Count > 0 && !HasAnyRole(actor.Roles, requiredRoles))
        {
            return Results.Problem(
                title: "Forbidden",
                detail: $"Actor '{actor.Subject}' does not hold any of the " +
                        $"roles required by node '{nodeId}': " +
                        string.Join(", ", requiredRoles),
                statusCode: StatusCodes.Status403Forbidden,
                type: "https://meridian.dev/problems/forbidden");
        }

        var formKey = step.FormKey ?? node.FormKey;
        var formVersion = step.FormVersion ?? node.FormVersion;
        if (string.IsNullOrWhiteSpace(formKey) || formVersion is null)
        {
            return Conflict($"Node '{nodeId}' has no pinned form definition.");
        }

        var formRecord = await _formDefinitions.GetByKeyAndVersionAsync(
            session,
            formKey,
            formVersion.Value,
            cancellationToken).ConfigureAwait(false);
        if (formRecord is null)
        {
            return Conflict(
                $"Form '{formKey}' version {formVersion} was not found.");
        }

        var form = new FormDefinition(
            formRecord.FormKey,
            formRecord.Version,
            ApiJson.Parse(formRecord.JsonSchema),
            ApiJson.Parse(formRecord.UiSchema));

        var processing = _formEngine.ProcessSubmission(
            form,
            submittedPayload,
            actor.Actor);
        if (!processing.IsValid)
        {
            var problem = processing.Problem
                ?? new FormValidationProblem
                {
                    Detail = "The submitted form payload failed validation."
                };
            return Results.Json(
                problem,
                ApiJson.Options,
                "application/problem+json",
                StatusCodes.Status422UnprocessableEntity);
        }

        var now = _timeProvider.GetUtcNow();
        var traceParent = Activity.Current?.Id ?? run.TraceParent;
        var traceState = Activity.Current?.TraceStateString;
        var sanitizedJson = processing.Data.GetRawText();

        var submission = await _submissions.InsertAsync(
            session,
            form.FormKey,
            form.Version,
            sanitizedJson,
            actor.Subject,
            actor.Roles,
            runId,
            step.Id,
            cancellationToken).ConfigureAwait(false);

        await _steps.UpdateOutputAsync(
            session,
            step.Id,
            "Succeeded",
            sanitizedJson,
            errorMessage: null,
            completedAt: now,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        var stepRecords = await _steps.ListByRunAsync(
            session,
            runId,
            cancellationToken).ConfigureAwait(false);
        var runState = WorkflowStateMapper.ToRunState(
            run,
            definition,
            stepRecords,
            traceParent);
        var expressionContext =
            WorkflowExecutionEngine.BuildExpressionContext(runState);

        await AppendAuditAsync(
            session,
            runId,
            WorkflowAuditEventTypes.FormSubmitted,
            actor,
            new
            {
                nodeId,
                actor = actor.Subject,
                roles = actor.Roles,
                output = processing.Data
            },
            traceParent,
            cancellationToken).ConfigureAwait(false);

        if (processing.StrippedPaths.Count > 0)
        {
            await AppendAuditAsync(
                session,
                runId,
                "SanitizedFieldsStripped",
                actor,
                new { nodeId, strippedPaths = processing.StrippedPaths },
                traceParent,
                cancellationToken).ConfigureAwait(false);
        }

        await AppendAuditAsync(
            session,
            runId,
            WorkflowAuditEventTypes.StepSucceeded,
            actor,
            new { nodeId, attempt = step.Attempt, output = processing.Data },
            traceParent,
            cancellationToken).ConfigureAwait(false);

        var matchedNodes = new List<string>();
        foreach (var edge in definition.Execution.Edges.Where(edge =>
                     string.Equals(edge.From, nodeId, StringComparison.Ordinal)))
        {
            bool matches;
            try
            {
                matches = string.IsNullOrWhiteSpace(edge.When)
                    ? true
                    : _evaluator.EvaluateCondition(edge.When, expressionContext);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException)
            {
                await AppendAuditAsync(
                    session,
                    runId,
                    WorkflowAuditEventTypes.EdgeEvaluated,
                    actor,
                    new
                    {
                        from = edge.From,
                        to = edge.To,
                        when = edge.When,
                        error = exception.Message
                    },
                    traceParent,
                    cancellationToken).ConfigureAwait(false);
                return Results.Problem(
                    title: "Edge evaluation failed",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    type: "https://meridian.dev/problems/edge-evaluation-failed");
            }

            await AppendAuditAsync(
                session,
                runId,
                WorkflowAuditEventTypes.EdgeEvaluated,
                actor,
                new
                {
                    from = edge.From,
                    to = edge.To,
                    when = edge.When,
                    matched = matches
                },
                traceParent,
                cancellationToken).ConfigureAwait(false);

            if (matches)
            {
                matchedNodes.Add(edge.To);
            }
        }

        var stateJson = WorkflowStateMapper.SerializeState(
            runState.StartedBy,
            traceState,
            runState.ErrorMessage);
        string finalStatus;
        string? finalCurrentNodeId;

        if (matchedNodes.Count == 0)
        {
            finalStatus = "Completed";
            finalCurrentNodeId = nodeId;
            var updated = await _runs.UpdateStateAsync(
                session,
                runId,
                run.RowVersion,
                finalStatus,
                stateJson,
                finalCurrentNodeId,
                completedAt: now,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (updated is null)
            {
                return RunConcurrencyConflict(runId);
            }

            await AppendAuditAsync(
                session,
                runId,
                WorkflowAuditEventTypes.RunCompleted,
                actor,
                new
                {
                    definitionKey = run.DefinitionKey,
                    definitionVersion = run.DefinitionVersion
                },
                traceParent,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            string? firstRunnable = null;
            string? firstHuman = null;

            foreach (var nextNodeId in matchedNodes.Distinct(StringComparer.Ordinal))
            {
                if (!definition.Execution.Nodes.TryGetValue(
                        nextNodeId,
                        out var nextNode))
                {
                    return Conflict(
                        $"Edge target '{nextNodeId}' is not a workflow node.");
                }

                if (nextNode.Type == WorkflowNodeTypes.Activity ||
                    nextNode.Type == WorkflowNodeTypes.Transform)
                {
                    firstRunnable ??= nextNodeId;
                    await EnqueueStepAsync(
                        session,
                        runId,
                        nextNodeId,
                        traceParent,
                        traceState,
                        availableAt: null,
                        cancellationToken).ConfigureAwait(false);
                }
                else if (nextNode.Type == WorkflowNodeTypes.HumanForm)
                {
                    firstHuman ??= nextNodeId;
                    var prefillProblem = await SuspendNextHumanStepAsync(
                        session,
                        runId,
                        nextNodeId,
                        nextNode,
                        actor,
                        expressionContext,
                        traceParent,
                        now,
                        cancellationToken).ConfigureAwait(false);
                    if (prefillProblem is not null)
                    {
                        return prefillProblem;
                    }
                }
                else
                {
                    return Conflict(
                        $"Node '{nextNodeId}' has unsupported type '{nextNode.Type}'.");
                }
            }

            finalStatus = firstRunnable is not null ? "Running" : "Suspended";
            finalCurrentNodeId = firstRunnable ?? firstHuman;
            var updated = await _runs.UpdateStateAsync(
                session,
                runId,
                run.RowVersion,
                finalStatus,
                stateJson,
                finalCurrentNodeId,
                completedAt: null,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (updated is null)
            {
                return RunConcurrencyConflict(runId);
            }
        }

        await session.CommitAsync(cancellationToken).ConfigureAwait(false);

        return Results.Json(
            new
            {
                submissionId = submission.Id,
                runId,
                status = finalStatus,
                currentNodeId = finalCurrentNodeId,
                strippedPaths = processing.StrippedPaths
            },
            ApiJson.Options);
    }

    public async Task<IResult> GetSubmissionAsync(
        TenantActorContext actor,
        Guid submissionId,
        CancellationToken cancellationToken)
    {
        await using var session = await _sessions
            .CreateAsync(actor.TenantId, cancellationToken)
            .ConfigureAwait(false);

        var submission = await _submissions.GetByIdAsync(
            session,
            submissionId,
            cancellationToken).ConfigureAwait(false);
        if (submission is null)
        {
            return NotFound($"Submission '{submissionId}' was not found.");
        }

        var formRecord = await _formDefinitions.GetByKeyAndVersionAsync(
            session,
            submission.FormKey,
            submission.FormVersion,
            cancellationToken).ConfigureAwait(false);
        if (formRecord is null)
        {
            return Conflict(
                $"Form '{submission.FormKey}' version " +
                $"{submission.FormVersion} was not found.");
        }

        var form = new FormDefinition(
            formRecord.FormKey,
            formRecord.Version,
            ApiJson.Parse(formRecord.JsonSchema),
            ApiJson.Parse(formRecord.UiSchema));
        var stored = ApiJson.Parse(submission.DataJson);
        var redacted = _formEngine.RedactForRead(form, stored, actor.Actor);

        return Results.Json(
            new
            {
                id = submission.Id,
                formKey = submission.FormKey,
                formVersion = submission.FormVersion,
                runId = submission.RunId,
                stepId = submission.StepId,
                submittedBy = submission.SubmittedBy,
                submittedRoles = submission.SubmittedRoles,
                createdAt = submission.CreatedAt,
                data = redacted
            },
            ApiJson.Options);
    }

    private async Task<IResult?> SuspendNextHumanStepAsync(
        ITenantDbSession session,
        Guid runId,
        string nodeId,
        WorkflowNode node,
        TenantActorContext actor,
        ExpressionContext expressionContext,
        string? traceParent,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        JsonElement? prefill = null;
        if (node.InputMapOrEmpty.Count > 0)
        {
            try
            {
                prefill = _evaluator.EvaluateInputMap(
                    node.InputMapOrEmpty,
                    expressionContext);
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException)
            {
                return Results.Problem(
                    title: "Form pre-fill evaluation failed",
                    detail: exception.Message,
                    statusCode: StatusCodes.Status422UnprocessableEntity,
                    type: "https://meridian.dev/problems/prefill-evaluation-failed");
            }
        }

        var stepState = new WorkflowStepState
        {
            NodeId = nodeId,
            NodeType = WorkflowNodeTypes.HumanForm,
            Status = WorkflowStepStatus.Suspended,
            Attempt = 1,
            IdempotencyKey = BuildIdempotencyKey(runId, nodeId, 1),
            Input = prefill,
            AssignedRoles = node.AssigneeRolesOrEmpty.ToArray(),
            FormKey = node.FormKey,
            FormVersion = node.FormVersion,
            StartedAt = now
        };
        var record = WorkflowStateMapper.ToStepRecord(
            stepState,
            runId,
            session.TenantId);
        await _steps.UpsertAsync(session, record, cancellationToken)
            .ConfigureAwait(false);

        await AppendAuditAsync(
            session,
            runId,
            WorkflowAuditEventTypes.StepStarted,
            actor,
            new { nodeId, nodeType = WorkflowNodeTypes.HumanForm, attempt = 1 },
            traceParent,
            cancellationToken).ConfigureAwait(false);
        if (prefill is { } evaluatedPrefill)
        {
            await AppendAuditAsync(
                session,
                runId,
                WorkflowAuditEventTypes.ExpressionEvaluated,
                actor,
                new
                {
                    nodeId,
                    kind = "prefillInputMap",
                    expressions = node.InputMapOrEmpty,
                    result = evaluatedPrefill
                },
                traceParent,
                cancellationToken).ConfigureAwait(false);
        }

        await AppendAuditAsync(
            session,
            runId,
            WorkflowAuditEventTypes.StepSuspended,
            actor,
            new
            {
                nodeId,
                formKey = node.FormKey,
                formVersion = node.FormVersion,
                assignedRoles = node.AssigneeRolesOrEmpty
            },
            traceParent,
            cancellationToken).ConfigureAwait(false);
        return null;
    }

    private async Task EnqueueStepAsync(
        ITenantDbSession session,
        Guid runId,
        string nodeId,
        string? traceParent,
        string? traceState,
        DateTimeOffset? availableAt,
        CancellationToken cancellationToken)
    {
        var messageId = Guid.NewGuid();
        var message = new WorkflowStepExecuteMessage(
            messageId,
            session.TenantId,
            runId,
            nodeId,
            traceParent,
            traceState);

        await _outbox.EnqueueAsync(
            session,
            MeridianMessageTypes.WorkflowStepExecute,
            MeridianMessageTypes.WorkflowStepExecute,
            ApiJson.Serialize(message),
            traceParent,
            traceState,
            availableAt,
            cancellationToken,
            messageId).ConfigureAwait(false);
    }

    private async Task AppendAuditAsync(
        ITenantDbSession session,
        Guid runId,
        string eventType,
        TenantActorContext actor,
        object payload,
        string? traceParent,
        CancellationToken cancellationToken)
    {
        var payloadJson = payload as string ?? ApiJson.Serialize(payload);
        await _audit.AppendAsync(
            session,
            runId,
            eventType,
            actor.Subject,
            actor.Roles,
            payloadJson,
            traceParent,
            cancellationToken).ConfigureAwait(false);
    }

    private static object WorkflowPayload(WorkflowDefinitionRecord record) =>
        new
        {
            definitionKey = record.DefinitionKey,
            version = record.Version,
            status = record.Status,
            createdBy = record.CreatedBy,
            createdAt = record.CreatedAt,
            publishedAt = record.PublishedAt,
            execution = ApiJson.Parse(record.ExecutionJson),
            canvas = ApiJson.Parse(record.CanvasJson)
        };

    private static object FormPayload(FormDefinitionRecord record) =>
        new
        {
            formKey = record.FormKey,
            version = record.Version,
            createdBy = record.CreatedBy,
            createdAt = record.CreatedAt,
            jsonSchema = ApiJson.Parse(record.JsonSchema),
            uiSchema = ApiJson.Parse(record.UiSchema)
        };

    private static object StepPayload(WorkflowStepRecord record) =>
        new
        {
            stepId = record.Id,
            nodeId = record.NodeId,
            nodeType = record.NodeType,
            status = record.Status,
            attempt = record.Attempt,
            idempotencyKey = record.IdempotencyKey,
            input = record.InputJson is null
                ? (JsonElement?)null
                : ApiJson.Parse(record.InputJson),
            output = record.OutputJson is null
                ? (JsonElement?)null
                : ApiJson.Parse(record.OutputJson),
            errorMessage = record.ErrorMessage,
            nextRetryAt = record.NextRetryAt,
            assignedRoles = record.AssignedRoles,
            formKey = record.FormKey,
            formVersion = record.FormVersion,
            startedAt = record.StartedAt,
            completedAt = record.CompletedAt
        };

    private static bool TryReadWorkflow(
        JsonElement body,
        out WorkflowDefinitionDocument document,
        out string error)
    {
        document = null!;
        error = string.Empty;

        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("definitionKey", out var keyElement) ||
            keyElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(keyElement.GetString()) ||
            !body.TryGetProperty("version", out var versionElement) ||
            !versionElement.TryGetInt32(out var version) ||
            version <= 0 ||
            !body.TryGetProperty("execution", out var executionElement))
        {
            error = "definitionKey, version and execution are required.";
            return false;
        }

        WorkflowExecutionGraph? execution;
        try
        {
            execution = JsonSerializer.Deserialize<WorkflowExecutionGraph>(
                executionElement,
                ApiJson.Options);
        }
        catch (JsonException exception)
        {
            error = "execution is not valid: " + exception.Message;
            return false;
        }

        if (execution is null)
        {
            error = "execution is required.";
            return false;
        }

        var canvas = body.TryGetProperty("canvas", out var canvasElement)
            ? canvasElement.Clone()
            : ApiJson.Parse("{}");
        document = new WorkflowDefinitionDocument(
            keyElement.GetString()!,
            version,
            execution,
            canvas);
        return true;
    }

    private static bool HasAnyRole(
        IReadOnlyList<string> actorRoles,
        IReadOnlyList<string> requiredRoles)
    {
        foreach (var required in requiredRoles)
        {
            foreach (var role in actorRoles)
            {
                if (string.Equals(
                        required,
                        role,
                        StringComparison.OrdinalIgnoreCase))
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

    private static IResult BadRequest(string code, string detail) =>
        Results.Problem(
            title: "Bad request",
            detail: detail,
            statusCode: StatusCodes.Status400BadRequest,
            type: $"https://meridian.dev/problems/{code}");

    private static IResult NotFound(string detail) =>
        Results.Problem(
            title: "Not found",
            detail: detail,
            statusCode: StatusCodes.Status404NotFound,
            type: "https://meridian.dev/problems/not-found");

    private static IResult Conflict(string detail) =>
        Results.Problem(
            title: "Conflict",
            detail: detail,
            statusCode: StatusCodes.Status409Conflict,
            type: "https://meridian.dev/problems/conflict");

    private static IResult RunConcurrencyConflict(Guid runId) =>
        Conflict(
            $"Run '{runId}' was modified concurrently. Retry the operation.");
}
