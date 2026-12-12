using Meridian.Persistence.Postgres.Models;
using Npgsql;

namespace Meridian.Persistence.Postgres.Repositories;

internal static class RepositoryMappers
{
    internal static WorkflowDefinitionRecord MapWorkflowDefinition(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetString("definition_key"),
            reader.GetInt32("version"),
            reader.GetString("status"),
            reader.GetString("execution_json"),
            reader.GetString("canvas_json"),
            reader.GetString("created_by"),
            reader.GetDateTimeOffset("created_at"),
            reader.GetNullableDateTimeOffset("published_at"));

    internal static WorkflowRunRecord MapWorkflowRun(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetString("definition_key"),
            reader.GetInt32("definition_version"),
            reader.GetString("status"),
            reader.GetNullableString("current_node_id"),
            reader.GetString("input_json"),
            reader.GetString("state_json"),
            reader.GetString("started_by"),
            reader.GetNullableString("traceparent"),
            reader.GetDateTimeOffset("created_at"),
            reader.GetDateTimeOffset("updated_at"),
            reader.GetNullableDateTimeOffset("completed_at"),
            reader.GetInt32("row_version"));

    internal static WorkflowStepRecord MapWorkflowStep(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetGuid("run_id"),
            reader.GetString("node_id"),
            reader.GetString("node_type"),
            reader.GetString("status"),
            reader.GetInt32("attempt"),
            reader.GetString("idempotency_key"),
            reader.GetNullableString("input_json"),
            reader.GetNullableString("output_json"),
            reader.GetNullableString("error_message"),
            reader.GetNullableDateTimeOffset("next_retry_at"),
            reader.GetStringArray("assigned_roles"),
            reader.GetNullableString("form_key"),
            reader.GetNullableInt32("form_version"),
            reader.GetNullableDateTimeOffset("started_at"),
            reader.GetNullableDateTimeOffset("completed_at"));

    internal static FormDefinitionRecord MapFormDefinition(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetString("form_key"),
            reader.GetInt32("version"),
            reader.GetString("json_schema"),
            reader.GetString("ui_schema"),
            reader.GetString("created_by"),
            reader.GetDateTimeOffset("created_at"));

    internal static FormSubmissionRecord MapFormSubmission(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetString("form_key"),
            reader.GetInt32("form_version"),
            reader.GetNullableGuid("run_id"),
            reader.GetNullableGuid("step_id"),
            reader.GetString("data_json"),
            reader.GetString("submitted_by"),
            reader.GetStringArray("submitted_roles"),
            reader.GetDateTimeOffset("created_at"));

    internal static OutboxMessageRecord MapOutboxMessage(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetString("message_type"),
            reader.GetString("routing_key"),
            reader.GetString("payload_json"),
            reader.GetNullableString("traceparent"),
            reader.GetNullableString("tracestate"),
            reader.GetString("status"),
            reader.GetInt32("attempts"),
            reader.GetDateTimeOffset("available_at"),
            reader.GetNullableDateTimeOffset("locked_until"),
            reader.GetNullableString("locked_by"),
            reader.GetNullableString("last_error"),
            reader.GetDateTimeOffset("created_at"),
            reader.GetNullableDateTimeOffset("published_at"));

    internal static AuditEventRecord MapAuditEvent(this NpgsqlDataReader reader) =>
        new(
            reader.GetGuid("id"),
            reader.GetGuid("tenant_id"),
            reader.GetNullableGuid("run_id"),
            reader.GetString("event_type"),
            reader.GetString("actor_subject"),
            reader.GetStringArray("actor_roles"),
            reader.GetNullableString("traceparent"),
            reader.GetString("payload_json"),
            reader.GetDateTimeOffset("created_at"));
}
