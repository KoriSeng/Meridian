using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class FormDefinitionRepository
{
    private const string Columns =
        "id, tenant_id, form_key, version, json_schema, ui_schema, created_by, created_at";

    public async Task<FormDefinitionRecord> UpsertAsync(
        ITenantDbSession session,
        string formKey,
        int version,
        string jsonSchema,
        string uiSchema,
        string createdBy,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonSchema);
        ArgumentException.ThrowIfNullOrWhiteSpace(uiSchema);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdBy);

        var id = Guid.NewGuid();
        var sql = $"""
            INSERT INTO form_definitions
                (id, tenant_id, form_key, version, json_schema, ui_schema, created_by)
            VALUES
                (@id, @tenantId, @formKey, @version, @jsonSchema, @uiSchema, @createdBy)
            ON CONFLICT (tenant_id, form_key, version) DO UPDATE SET
                json_schema = EXCLUDED.json_schema,
                ui_schema = EXCLUDED.ui_schema
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("formKey", formKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("version", version));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("jsonSchema", jsonSchema));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("uiSchema", uiSchema));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("createdBy", createdBy));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapFormDefinition();
    }

    public Task<FormDefinitionRecord> CreateAsync(
        ITenantDbSession session,
        string formKey,
        int version,
        string jsonSchema,
        string uiSchema,
        string createdBy,
        CancellationToken cancellationToken = default) =>
        UpsertAsync(session, formKey, version, jsonSchema, uiSchema, createdBy, cancellationToken);

    public async Task<IReadOnlyList<FormDefinitionRecord>> ListAsync(
        ITenantDbSession session,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM form_definitions
            WHERE tenant_id = @tenantId
            ORDER BY form_key, version;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));

        var results = new List<FormDefinitionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapFormDefinition());
        }

        return results;
    }

    public async Task<FormDefinitionRecord?> GetByKeyAndVersionAsync(
        ITenantDbSession session,
        string formKey,
        int version,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formKey);

        var sql = $"""
            SELECT {Columns}
            FROM form_definitions
            WHERE tenant_id = @tenantId
              AND form_key = @formKey
              AND version = @version;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("formKey", formKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("version", version));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapFormDefinition()
            : null;
    }
}
