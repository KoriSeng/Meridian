using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class WorkflowRunRepository
{
    private const string Columns =
        "id, tenant_id, definition_key, definition_version, status, current_node_id, input_json, state_json, started_by, traceparent, created_at, updated_at, completed_at, row_version";

    public async Task<WorkflowRunRecord> CreateAsync(
        ITenantDbSession session,
        string definitionKey,
        int definitionVersion,
        string inputJson,
        string startedBy,
        string? traceParent = null,
        string status = "Pending",
        string? currentNodeId = null,
        CancellationToken cancellationToken = default,
        string stateJson = "{}")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(startedBy);
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateJson);

        var id = Guid.NewGuid();
        var sql = $"""
            INSERT INTO workflow_runs
                (id, tenant_id, definition_key, definition_version, status, current_node_id, input_json, state_json, started_by, traceparent)
            VALUES
                (@id, @tenantId, @definitionKey, @definitionVersion, @status, @currentNodeId, @inputJson, @stateJson, @startedBy, @traceParent)
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("definitionKey", definitionKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("definitionVersion", definitionVersion));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", status));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("currentNodeId", currentNodeId));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("inputJson", inputJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("stateJson", stateJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("startedBy", startedBy));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("traceParent", traceParent));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapWorkflowRun();
    }

    public async Task<WorkflowRunRecord?> GetByIdAsync(
        ITenantDbSession session,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM workflow_runs
            WHERE tenant_id = @tenantId
              AND id = @runId;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowRun()
            : null;
    }

    /// <summary>
    /// Updates run state using optimistic concurrency. Returns <c>null</c> when
    /// <paramref name="expectedRowVersion"/> no longer matches (a concurrent
    /// writer won the race).
    /// </summary>
    public async Task<WorkflowRunRecord?> UpdateStateAsync(
        ITenantDbSession session,
        Guid runId,
        int expectedRowVersion,
        string status,
        string stateJson,
        string? currentNodeId = null,
        DateTimeOffset? completedAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(status);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateJson);

        var sql = $"""
            UPDATE workflow_runs
            SET status = @status,
                current_node_id = @currentNodeId,
                state_json = @stateJson,
                updated_at = now(),
                completed_at = @completedAt,
                row_version = row_version + 1
            WHERE tenant_id = @tenantId
              AND id = @runId
              AND row_version = @expectedRowVersion
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("expectedRowVersion", expectedRowVersion));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("status", status));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("stateJson", stateJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("currentNodeId", currentNodeId));
        command.Parameters.Add(PostgresPersistenceHelpers.TimestampTz("completedAt", completedAt));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowRun()
            : null;
    }
}
