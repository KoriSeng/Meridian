using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

public sealed class AuditEventRepository
{
    private const string Columns =
        "id, tenant_id, run_id, event_type, actor_subject, actor_roles, traceparent, payload_json, created_at";

    public async Task<Guid> AppendAsync(
        ITenantDbSession session,
        Guid? runId,
        string eventType,
        string actorSubject,
        IReadOnlyList<string> actorRoles,
        string payloadJson,
        string? traceParent = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(actorSubject);
        ArgumentNullException.ThrowIfNull(actorRoles);
        ArgumentException.ThrowIfNullOrWhiteSpace(payloadJson);

        var id = Guid.NewGuid();
        const string sql = """
            INSERT INTO audit_events
                (id, tenant_id, run_id, event_type, actor_subject, actor_roles, traceparent, payload_json)
            VALUES
                (@id, @tenantId, @runId, @eventType, @actorSubject, @actorRoles, @traceParent, @payloadJson);
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("id", id));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("eventType", eventType));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("actorSubject", actorSubject));
        command.Parameters.Add(PostgresPersistenceHelpers.TextArray("actorRoles", actorRoles));
        command.Parameters.Add(PostgresPersistenceHelpers.Text("traceParent", traceParent));
        command.Parameters.Add(PostgresPersistenceHelpers.Jsonb("payloadJson", payloadJson));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return id;
    }

    public async Task<IReadOnlyList<AuditEventRecord>> ListByRunAsync(
        ITenantDbSession session,
        Guid runId,
        CancellationToken cancellationToken = default)
    {
        var sql = $"""
            SELECT {Columns}
            FROM audit_events
            WHERE tenant_id = @tenantId
              AND run_id = @runId
            ORDER BY created_at, id;
            """;

        await using var command = PostgresPersistenceHelpers.CreateCommand(session, sql);
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("tenantId", session.TenantId));
        command.Parameters.Add(PostgresPersistenceHelpers.Uuid("runId", runId));

        var results = new List<AuditEventRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(reader.MapAuditEvent());
        }

        return results;
    }
}
