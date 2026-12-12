using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class WorkflowStepRepository
{
    private const string Columns =
        "id, tenant_id, run_id, node_id, node_type, status, attempt, idempotency_key, input_json, output_json, error_message, next_retry_at, assigned_roles, form_key, form_version, started_at, completed_at";

    public Task<WorkflowStepRecord> InsertAsync(
        ITenantDbSession session,
        Guid runId,
        string nodeId,
        string nodeType,
        string status,
        int attempt,
        string idempotencyKey,
        string? inputJson = null,
        IReadOnlyList<string>? assignedRoles = null,
        string? formKey = null,
        int? formVersion = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null,
        CancellationToken cancellationToken = default)
    {
        var step = new WorkflowStepRecord(
            Guid.NewGuid(),
            session.TenantId,
            runId,
            nodeId,
            nodeType,
            status,
            attempt,
            idempotencyKey,
            inputJson,
            OutputJson: null,
            ErrorMessage: null,
            NextRetryAt: null,
            assignedRoles?.ToArray() ?? [],
            formKey,
            formVersion,
            startedAt,
            completedAt);

        return InsertAsync(session, step, cancellationToken);
    }

    public async Task<WorkflowStepRecord> InsertAsync(
        ITenantDbSession session,
        WorkflowStepRecord step,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        var sql = $"""
            INSERT INTO workflow_steps
                (id, tenant_id, run_id, node_id, node_type, status, attempt, idempotency_key,
                 input_json, output_json, error_message, next_retry_at, assigned_roles,
                 form_key, form_version, started_at, completed_at)
            VALUES
                (@id, @tenantId, @runId, @nodeId, @nodeType, @status, @attempt, @idempotencyKey,
                 @inputJson, @outputJson, @errorMessage, @nextRetryAt, @assignedRoles,
                 @formKey, @formVersion, @startedAt, @completedAt)
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        AddStepParameters(command, session.TenantId, step);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapWorkflowStep();
    }

    public async Task<WorkflowStepRecord> UpsertAsync(
        ITenantDbSession session,
        WorkflowStepRecord step,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);

        var sql = $"""
            INSERT INTO workflow_steps
                (id, tenant_id, run_id, node_id, node_type, status, attempt, idempotency_key,
                 input_json, output_json, error_message, next_retry_at, assigned_roles,
                 form_key, form_version, started_at, completed_at)
            VALUES
                (@id, @tenantId, @runId, @nodeId, @nodeType, @status, @attempt, @idempotencyKey,
                 @inputJson, @outputJson, @errorMessage, @nextRetryAt, @assignedRoles,
                 @formKey, @formVersion, @startedAt, @completedAt)
            ON CONFLICT (tenant_id, run_id, node_id, attempt) DO UPDATE SET
                node_type = EXCLUDED.node_type,
                status = EXCLUDED.status,
                idempotency_key = EXCLUDED.idempotency_key,
                input_json = EXCLUDED.input_json,
                output_json = EXCLUDED.output_json,
                error_message = EXCLUDED.error_message,
                next_retry_at = EXCLUDED.next_retry_at,
                assigned_roles = EXCLUDED.assigned_roles,
                form_key = EXCLUDED.form_key,
                form_version = EXCLUDED.form_version,
                started_at = EXCLUDED.started_at,
                completed_at = EXCLUDED.completed_at
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        AddStepParameters(command, session.TenantId, step);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapWorkflowStep();
    }

    public async Task<WorkflowStepRecord?> GetByRunAndNodeAsync(
        ITenantDbSession session,
        Guid runId,
        string nodeId,
        int? attempt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        var sql = $"""
            SELECT {Columns}
            FROM workflow_steps
            WHERE tenant_id = @tenantId
              AND run_id = @runId
              AND node_id = @nodeId
            """;
        if (attempt.HasValue)
        {
            sql += "  AND attempt = @attempt\n";
        }

        sql += attempt.HasValue
            ? "ORDER BY attempt DESC;"
            : "ORDER BY attempt DESC\nLIMIT 1;";

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("nodeId", nodeId));
        if (attempt.HasValue)
        {
            command.Parameters.Add(PostgresPersistenceHelpers.Int("attempt", attempt.Value));
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowStep()
            : null;
    }

    public async Task<IReadOnlyList<WorkflowStepRecord>> ListByRunAsync(
        ITenantDbSession session,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM workflow_steps
            WHERE tenant_id = @tenantId
              AND run_id = @runId
            ORDER BY node_id, attempt;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));

        var results = new List<WorkflowStepRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapWorkflowStep());
        }

        return results;
    }

    public async Task<WorkflowStepRecord?> UpdateStatusAsync(
        ITenantDbSession session,
        Guid stepId,
        string status,
        string? errorMessage = null,
        DateTimeOffset? startedAt = null,
        DateTimeOffset? completedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);

        var sql = $"""
            UPDATE workflow_steps
            SET status = @status,
                error_message = @errorMessage,
                started_at = COALESCE(@startedAt, started_at),
                completed_at = COALESCE(@completedAt, completed_at)
            WHERE tenant_id = @tenantId
              AND id = @stepId
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("stepId", stepId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", status));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("errorMessage", errorMessage));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("startedAt", startedAt));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("completedAt", completedAt));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowStep()
            : null;
    }

    public async Task<WorkflowStepRecord?> UpdateOutputAsync(
        ITenantDbSession session,
        Guid stepId,
        string status,
        string? outputJson,
        string? errorMessage = null,
        DateTimeOffset? completedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);

        var sql = $"""
            UPDATE workflow_steps
            SET status = @status,
                output_json = @outputJson,
                error_message = @errorMessage,
                completed_at = @completedAt
            WHERE tenant_id = @tenantId
              AND id = @stepId
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("stepId", stepId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", status));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("outputJson", outputJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("errorMessage", errorMessage));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("completedAt", completedAt));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowStep()
            : null;
    }

    public async Task<WorkflowStepRecord?> UpdateRetryAsync(
        ITenantDbSession session,
        Guid stepId,
        int attempt,
        string status,
        DateTimeOffset? nextRetryAt,
        string? errorMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);

        var sql = $"""
            UPDATE workflow_steps
            SET attempt = @attempt,
                status = @status,
                next_retry_at = @nextRetryAt,
                error_message = @errorMessage,
                completed_at = NULL
            WHERE tenant_id = @tenantId
              AND id = @stepId
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("stepId", stepId));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("attempt", attempt));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", status));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("nextRetryAt", nextRetryAt));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("errorMessage", errorMessage));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowStep()
            : null;
    }

    private static void AddStepParameters(
        NpgsqlCommand command,
        Guid tenantId,
        WorkflowStepRecord step)
    {
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", step.Id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", tenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", step.RunId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("nodeId", step.NodeId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("nodeType", step.NodeType));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", step.Status));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("attempt", step.Attempt));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("idempotencyKey", step.IdempotencyKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("inputJson", step.InputJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("outputJson", step.OutputJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("errorMessage", step.ErrorMessage));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("nextRetryAt", step.NextRetryAt));
        command.Parameters.Add(PostgresPersistenceHelpers.TextArray("assignedRoles", step.AssignedRoles));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("formKey", step.FormKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("formVersion", step.FormVersion));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("startedAt", step.StartedAt));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("completedAt", step.CompletedAt));
    }
}
