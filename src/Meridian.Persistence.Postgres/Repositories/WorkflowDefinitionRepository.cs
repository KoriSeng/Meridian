using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class WorkflowDefinitionRepository
{
    private const string Columns =
        "id, tenant_id, definition_key, version, status, execution_json, canvas_json, created_by, created_at, published_at";

    public async Task<WorkflowDefinitionRecord> CreateDraftAsync(
        ITenantDbSession session,
        string definitionKey,
        int version,
        string executionJson,
        string createdBy,
        string canvasJson = "{}",
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdBy);

        var id = Guid.NewGuid();
        var sql = $"""
            INSERT INTO workflow_definitions
                (id, tenant_id, definition_key, version, status, execution_json, canvas_json, created_by)
            VALUES
                (@id, @tenantId, @definitionKey, @version, 'Draft', @executionJson, @canvasJson, @createdBy)
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("definitionKey", definitionKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("version", version));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("executionJson", executionJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("canvasJson", canvasJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("createdBy", createdBy));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapWorkflowDefinition();
    }

    public async Task<WorkflowDefinitionRecord?> PublishAsync(
        ITenantDbSession session,
        string definitionKey,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);

        var sql = $"""
            UPDATE workflow_definitions
            SET status = 'Published',
                published_at = now()
            WHERE tenant_id = @tenantId
              AND definition_key = @definitionKey
              AND version = @version
              AND status = 'Draft'
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("definitionKey", definitionKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("version", version));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowDefinition()
            : null;
    }

    public async Task<WorkflowDefinitionRecord?> GetByKeyAndVersionAsync(
        ITenantDbSession session,
        string definitionKey,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKey);

        var sql = $"""
            SELECT {Columns}
            FROM workflow_definitions
            WHERE tenant_id = @tenantId
              AND definition_key = @definitionKey
              AND version = @version;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("definitionKey", definitionKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("version", version));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapWorkflowDefinition()
            : null;
    }

    public async Task<IReadOnlyList<WorkflowDefinitionRecord>> ListAsync(
        ITenantDbSession session,
        string? definitionKey = null,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM workflow_definitions
            WHERE tenant_id = @tenantId
            """;
        if (definitionKey is not null)
        {
            sql += "    AND definition_key = @definitionKey\n";
        }

        sql += "ORDER BY definition_key, version;";

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        if (definitionKey is not null)
        {
            command.Parameters.Add(PostgresPersistenceHelpers.Text("definitionKey", definitionKey));
        }

        var results = new List<WorkflowDefinitionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapWorkflowDefinition());
        }

        return results;
    }
}
