-- 001_init_roles_and_schema.sql
--
-- Meridian Milestone 1: application role, tenant-owned schema, forced RLS,
-- immutability/append-only triggers, and SECURITY DEFINER outbox relay functions.
--
-- Migrations run as the database owner (meridian_admin). The runtime role
-- (meridian_app) is deliberately NOSUPERUSER / NOBYPASSRLS so forced RLS applies.

SET search_path = public, pg_temp;

DO $do$
BEGIN
    IF NOT EXISTS (SELECT 1 FROM pg_catalog.pg_roles WHERE rolname = 'meridian_app') THEN
        CREATE ROLE meridian_app
            WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS
            PASSWORD 'meridian_app_password';
    ELSE
        ALTER ROLE meridian_app
            WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS
            PASSWORD 'meridian_app_password';
    END IF;
END
$do$;

GRANT USAGE ON SCHEMA public TO meridian_app;

-- Fail-closed tenant resolver: unset/empty setting yields NULL, so every
-- tenant_id = meridian_current_tenant_id() predicate evaluates to false.
CREATE OR REPLACE FUNCTION meridian_current_tenant_id()
RETURNS uuid
LANGUAGE sql
STABLE
AS $function$
    SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid;
$function$;

-- ---------------------------------------------------------------------------
-- Tenant-owned tables (TDD section 4.2)
-- ---------------------------------------------------------------------------

CREATE TABLE workflow_definitions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    definition_key text NOT NULL,
    version integer NOT NULL,
    status text NOT NULL,
    execution_json jsonb NOT NULL,
    canvas_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    published_at timestamptz NULL,
    UNIQUE (tenant_id, definition_key, version)
);

CREATE TABLE workflow_runs (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    definition_key text NOT NULL,
    definition_version integer NOT NULL,
    status text NOT NULL,
    current_node_id text NULL,
    input_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    state_json jsonb NOT NULL DEFAULT '{}'::jsonb,
    started_by text NOT NULL,
    traceparent text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    completed_at timestamptz NULL,
    row_version integer NOT NULL DEFAULT 1
);

CREATE TABLE workflow_steps (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    run_id uuid NOT NULL REFERENCES workflow_runs(id) ON DELETE CASCADE,
    node_id text NOT NULL,
    node_type text NOT NULL,
    status text NOT NULL,
    attempt integer NOT NULL DEFAULT 1,
    idempotency_key text NOT NULL,
    input_json jsonb NULL,
    output_json jsonb NULL,
    error_message text NULL,
    next_retry_at timestamptz NULL,
    assigned_roles text[] NOT NULL DEFAULT '{}',
    form_key text NULL,
    form_version integer NULL,
    started_at timestamptz NULL,
    completed_at timestamptz NULL,
    UNIQUE (tenant_id, run_id, node_id, attempt),
    UNIQUE (tenant_id, idempotency_key)
);

CREATE TABLE form_definitions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    form_key text NOT NULL,
    version integer NOT NULL,
    json_schema jsonb NOT NULL,
    ui_schema jsonb NOT NULL DEFAULT '{}'::jsonb,
    created_by text NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (tenant_id, form_key, version)
);

CREATE TABLE form_submissions (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    form_key text NOT NULL,
    form_version integer NOT NULL,
    run_id uuid NULL REFERENCES workflow_runs(id) ON DELETE SET NULL,
    step_id uuid NULL REFERENCES workflow_steps(id) ON DELETE SET NULL,
    data_json jsonb NOT NULL,
    submitted_by text NOT NULL,
    submitted_roles text[] NOT NULL DEFAULT '{}',
    created_at timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE outbox_messages (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    message_type text NOT NULL,
    routing_key text NOT NULL,
    payload_json jsonb NOT NULL,
    traceparent text NULL,
    tracestate text NULL,
    status text NOT NULL DEFAULT 'Pending',
    attempts integer NOT NULL DEFAULT 0,
    available_at timestamptz NOT NULL DEFAULT now(),
    locked_until timestamptz NULL,
    locked_by text NULL,
    last_error text NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    published_at timestamptz NULL
);

CREATE INDEX ix_outbox_pending
    ON outbox_messages (available_at, created_at)
    WHERE status IN ('Pending', 'Processing');

CREATE TABLE inbox_processed (
    tenant_id uuid NOT NULL,
    message_id uuid NOT NULL,
    consumer_name text NOT NULL,
    processed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tenant_id, message_id)
);

CREATE TABLE audit_events (
    id uuid PRIMARY KEY,
    tenant_id uuid NOT NULL,
    run_id uuid NULL,
    event_type text NOT NULL,
    actor_subject text NOT NULL,
    actor_roles text[] NOT NULL DEFAULT '{}',
    traceparent text NULL,
    payload_json jsonb NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------------
-- Forced row-level security: fail closed for every tenant-owned table.
-- ---------------------------------------------------------------------------

ALTER TABLE workflow_definitions ENABLE ROW LEVEL SECURITY;
ALTER TABLE workflow_definitions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON workflow_definitions
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE workflow_runs ENABLE ROW LEVEL SECURITY;
ALTER TABLE workflow_runs FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON workflow_runs
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE workflow_steps ENABLE ROW LEVEL SECURITY;
ALTER TABLE workflow_steps FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON workflow_steps
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE form_definitions ENABLE ROW LEVEL SECURITY;
ALTER TABLE form_definitions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON form_definitions
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE form_submissions ENABLE ROW LEVEL SECURITY;
ALTER TABLE form_submissions FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON form_submissions
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE outbox_messages ENABLE ROW LEVEL SECURITY;
ALTER TABLE outbox_messages FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON outbox_messages
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE inbox_processed ENABLE ROW LEVEL SECURITY;
ALTER TABLE inbox_processed FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON inbox_processed
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

ALTER TABLE audit_events ENABLE ROW LEVEL SECURITY;
ALTER TABLE audit_events FORCE ROW LEVEL SECURITY;
CREATE POLICY tenant_isolation ON audit_events
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());

-- ---------------------------------------------------------------------------
-- Table privileges for the runtime role (audit_events is append-only).
-- ---------------------------------------------------------------------------

GRANT SELECT, INSERT, UPDATE, DELETE ON
    workflow_definitions,
    workflow_runs,
    workflow_steps,
    form_definitions,
    form_submissions,
    outbox_messages,
    inbox_processed
TO meridian_app;

GRANT SELECT, INSERT ON audit_events TO meridian_app;
REVOKE UPDATE, DELETE ON audit_events FROM meridian_app;

-- ---------------------------------------------------------------------------
-- Published workflow definitions are immutable (execution, key, version).
-- ---------------------------------------------------------------------------

CREATE OR REPLACE FUNCTION meridian_prevent_published_definition_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $function$
BEGIN
    IF (OLD.status = 'Published' OR NEW.status = 'Published') AND (
        NEW.execution_json IS DISTINCT FROM OLD.execution_json
        OR NEW.definition_key IS DISTINCT FROM OLD.definition_key
        OR NEW.version IS DISTINCT FROM OLD.version
    ) THEN
        RAISE EXCEPTION 'Published workflow definitions are immutable';
    END IF;

    RETURN NEW;
END;
$function$;

CREATE TRIGGER trg_workflow_definitions_immutable
    BEFORE UPDATE ON workflow_definitions
    FOR EACH ROW
    EXECUTE FUNCTION meridian_prevent_published_definition_mutation();

-- ---------------------------------------------------------------------------
-- audit_events is append-only, including for the table owner.
-- ---------------------------------------------------------------------------

CREATE OR REPLACE FUNCTION meridian_prevent_audit_mutation()
RETURNS trigger
LANGUAGE plpgsql
AS $function$
BEGIN
    RAISE EXCEPTION 'audit_events is append-only';
END;
$function$;

CREATE TRIGGER trg_audit_events_append_only
    BEFORE UPDATE OR DELETE ON audit_events
    FOR EACH ROW
    EXECUTE FUNCTION meridian_prevent_audit_mutation();

-- ---------------------------------------------------------------------------
-- SECURITY DEFINER outbox relay functions (owned by CURRENT_USER).
--
-- The owner is the migration user (meridian_admin), which is the dev/test
-- superuser and table owner. This is what lets the relay claim work across
-- tenants while direct meridian_app reads remain RLS-isolated.
-- ---------------------------------------------------------------------------

CREATE OR REPLACE FUNCTION meridian_claim_outbox_batch(
    p_batch_size integer,
    p_worker_id text,
    p_lock_seconds integer)
RETURNS SETOF outbox_messages
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $function$
BEGIN
    RETURN QUERY
    WITH due_messages AS (
        SELECT id
        FROM outbox_messages
        WHERE (status = 'Pending' AND available_at <= now())
           OR (status = 'Processing' AND locked_until < now())
        ORDER BY available_at, created_at
        LIMIT p_batch_size
        FOR UPDATE SKIP LOCKED
    )
    UPDATE outbox_messages AS target
    SET status = 'Processing',
        locked_by = p_worker_id,
        locked_until = now() + make_interval(secs => p_lock_seconds),
        attempts = target.attempts + 1
    FROM due_messages
    WHERE target.id = due_messages.id
    RETURNING target.*;
END;
$function$;

CREATE OR REPLACE FUNCTION meridian_mark_outbox_published(
    p_tenant_id uuid,
    p_id uuid)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $function$
BEGIN
    UPDATE outbox_messages
    SET status = 'Published',
        published_at = now(),
        locked_until = NULL,
        locked_by = NULL
    WHERE tenant_id = p_tenant_id
      AND id = p_id;
END;
$function$;

CREATE OR REPLACE FUNCTION meridian_mark_outbox_retry(
    p_tenant_id uuid,
    p_id uuid,
    p_error text,
    p_delay_seconds integer,
    p_max_attempts integer)
RETURNS void
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $function$
BEGIN
    UPDATE outbox_messages
    SET status = CASE
                     WHEN attempts >= p_max_attempts THEN 'DeadLetter'
                     ELSE 'Pending'
                 END,
        available_at = CASE
                           WHEN attempts >= p_max_attempts THEN available_at
                           ELSE now() + make_interval(secs => p_delay_seconds)
                       END,
        last_error = p_error,
        locked_until = NULL,
        locked_by = NULL
    WHERE tenant_id = p_tenant_id
      AND id = p_id;
END;
$function$;

GRANT EXECUTE ON FUNCTION meridian_current_tenant_id() TO meridian_app;
GRANT EXECUTE ON FUNCTION meridian_claim_outbox_batch(integer, text, integer) TO meridian_app;
GRANT EXECUTE ON FUNCTION meridian_mark_outbox_published(uuid, uuid) TO meridian_app;
GRANT EXECUTE ON FUNCTION meridian_mark_outbox_retry(uuid, uuid, text, integer, integer) TO meridian_app;
