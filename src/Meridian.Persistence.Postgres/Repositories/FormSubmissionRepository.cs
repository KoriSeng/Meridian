using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class FormSubmissionRepository
{
    private const string Columns =
        "id, tenant_id, form_key, form_version, run_id, step_id, data_json, submitted_by, submitted_roles, created_at";

    public async Task<FormSubmissionRecord> InsertAsync(
        ITenantDbSession session,
        string formKey,
        int formVersion,
        string dataJson,
        string submittedBy,
        IReadOnlyList<string> submittedRoles,
        Guid? runId = null,
        Guid? stepId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(submittedBy);
        ArgumentNullException.ThrowIfNull(submittedRoles);

        var id = Guid.NewGuid();
        var sql = $"""
            INSERT INTO form_submissions
                (id, tenant_id, form_key, form_version, run_id, step_id, data_json, submitted_by, submitted_roles)
            VALUES
                (@id, @tenantId, @formKey, @formVersion, @runId, @stepId, @dataJson, @submittedBy, @submittedRoles)
            RETURNING {Columns};
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("formKey", formKey));
        command.Parameters.Add(PostgresPersistenceHelpers.Int("formVersion", formVersion));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("stepId", stepId));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("dataJson", dataJson));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("submittedBy", submittedBy));
        command.Parameters.Add(PostgresPersistenceHelpers.TextArray("submittedRoles", submittedRoles));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return reader.MapFormSubmission();
    }

    public async Task<FormSubmissionRecord?> GetByIdAsync(
        ITenantDbSession session,
        Guid submissionId,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM form_submissions
            WHERE tenant_id = @tenantId
              AND id = @submissionId;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("submissionId", submissionId));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? reader.MapFormSubmission()
            : null;
    }

    public async Task<IReadOnlyList<FormSubmissionRecord>> ListByRunAsync(
        ITenantDbSession session,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM form_submissions
            WHERE tenant_id = @tenantId
              AND run_id = @runId
            ORDER BY created_at, id;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));

        var results = new List<FormSubmissionRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapFormSubmission());
        }

        return results;
    }
}
