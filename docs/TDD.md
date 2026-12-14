# Meridian — Master Technical Design Document (TDD v0.1)

## 1. Overview & Non-Negotiable Architectural Constraints

**Meridian** is an Apache 2.0-licensed, headless, OIDC-agnostic workflow and form execution engine for enterprise and regulated domains, paired with an optional MIT-licensed React Flow visual designer adapter scaffold.

- **Runtime & Language:** .NET 10 (LTS), C# 14, Minimal APIs, `System.Text.Json`, `<Nullable>enable</Nullable>`, `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` (zero warnings, zero nullable warnings).
- **Topology:** Modular Monolith compiled into two stateless deployables (`Meridian.Api` and `Meridian.Worker`), plus a local dev host (`Meridian.Host.AllInOne`) running both in-process alongside `Meridian.Auth.DevStub` in Development.
- **Forbidden Packages (Zero Tolerance):** NEVER reference `MassTransit`, `NServiceBus`, `Hangfire`, `Quartz`, or `Elsa` anywhere in the solution.
- **Database:** PostgreSQL 18 via `Npgsql` (with Dapper or explicit parameterized SQL + embedded SQL migrations).
- **Messaging:** Thin async abstraction over `RabbitMQ.Client` v7+.
- **Expression Sandbox:** Hardened `Jint` engine (`MaxStatements = 500`, `LimitMemory = 4_000_000`, `TimeoutInterval = 50ms`, CLR interop disabled, recursively frozen immutable context).
- **Forms:** Dual-Schema contract (`json_schema` Draft 2020-12 via `JsonSchema.Net` + opaque `ui_schema`), anti-mass-assignment stripping (`x-write-roles` + undeclared properties), RBAC field redaction (`x-read-roles` -> `"[REDACTED]"` or omit).

---

## 2. Repository Layout & License Split

```text
meridian/
├── LICENSE                                # Apache 2.0 (Repository default)
├── .gitignore
├── Directory.Build.props                  # net10.0, C# 14, Nullable=enable, TreatWarningsAsErrors=true
├── Meridian.sln                           # Classic .sln (`dotnet new sln -n Meridian --format sln`)
├── docs/
│   └── TDD.md
├── deploy/
│   └── docker-compose.yml                 # PostgreSQL 18 + RabbitMQ 4 (management UI)
├── src/
│   ├── Meridian.Abstractions/             # Zero-dependency plugin SDK & contracts
│   ├── Meridian.Engine/                   # ~1,500-2,000 LOC JSON DAG runner + Jint sandbox
│   ├── Meridian.Forms/                    # Dual-Schema validator, mass-assignment stripper, RBAC redactor
│   ├── Meridian.Auth.Oidc/                # OIDC/OAuth 2.1 JWT auth + declarative claim mapper
│   ├── Meridian.Auth.DevStub/             # Dev-only JWKS + persona token minter
│   ├── Meridian.Persistence.Postgres/     # SQL migrations, RLS session wrapper, JSONB repos, SKIP LOCKED outbox
│   ├── Meridian.Messaging.RabbitMq/       # Thin async RabbitMQ.Client v7+ publisher & consumer host
│   ├── Meridian.Api/                      # Stateless HTTP API (Minimal APIs + OpenAPI)
│   ├── Meridian.Worker/                   # Background outbox relay + DAG step worker
│   ├── Meridian.Host.AllInOne/            # Local dev single-process host (API + Worker + DevStub)
│   └── Meridian.Testing/                  # In-memory WorkflowTestHarness (no Docker required)
├── tests/
│   ├── Meridian.Engine.Tests/
│   ├── Meridian.Forms.Tests/
│   └── Meridian.Integration.Tests/        # Testcontainers Postgres 18 + RabbitMQ (RLS + outbox + E2E)
└── packages/
    └── designer-reactflow/                # MIT LICENSE + TS contract types & React Flow adapter stub
```

### Project Dependency Graph (Acyclic)
- `Meridian.Abstractions` -> (`Microsoft.Extensions.DependencyInjection.Abstractions` only)
- `Meridian.Engine` -> `Meridian.Abstractions`, `Jint`
- `Meridian.Forms` -> `JsonSchema.Net`
- `Meridian.Auth.Oidc` -> `Microsoft.AspNetCore.Authentication.JwtBearer`
- `Meridian.Auth.DevStub` -> `System.IdentityModel.Tokens.Jwt` (or `Microsoft.IdentityModel.Tokens`)
- `Meridian.Persistence.Postgres` -> `Meridian.Abstractions`, `Meridian.Engine`, `Meridian.Forms`, `Npgsql`, `Dapper`
- `Meridian.Messaging.RabbitMq` -> `RabbitMQ.Client` (>= 7.0.0), `Microsoft.Extensions.Hosting.Abstractions`, `OpenTelemetry.Api`
- `Meridian.Testing` -> `Meridian.Abstractions`, `Meridian.Engine`, `Meridian.Forms`
- `Meridian.Api` -> `Meridian.Abstractions`, `Meridian.Engine`, `Meridian.Forms`, `Meridian.Auth.Oidc`, `Meridian.Persistence.Postgres`
- `Meridian.Worker` -> `Meridian.Abstractions`, `Meridian.Engine`, `Meridian.Persistence.Postgres`, `Meridian.Messaging.RabbitMq`
- `Meridian.Host.AllInOne` -> `Meridian.Api`, `Meridian.Worker`, `Meridian.Auth.DevStub`

---

## 3. Infrastructure (`deploy/docker-compose.yml`)

- `postgres`: `postgres:18-alpine`, `POSTGRES_DB=meridian`, `POSTGRES_USER=meridian_admin`, `POSTGRES_PASSWORD=meridian_dev_password`, port `5432:5432`, `pg_isready` healthcheck.
- `rabbitmq`: `rabbitmq:4-management-alpine`, `RABBITMQ_DEFAULT_USER=meridian`, `RABBITMQ_DEFAULT_PASS=meridian_dev_password`, ports `5672:5672` and `15672:15672`, `rabbitmq-diagnostics -q ping` healthcheck.

---

## 4. PostgreSQL 18 Schema, RLS & Outbox Architecture (`Meridian.Persistence.Postgres`)

### 4.1 Critical RLS Rules
1. **Non-superuser runtime role (`meridian_app`):**
   - Superusers bypass even `FORCE ROW LEVEL SECURITY`.
   - Migration `001_init_roles_and_schema.sql` MUST create role `meridian_app` (`LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS`) with password `'meridian_app_password'` (overridable or documented for dev/test) if it does not exist, and grant `USAGE` on schema `public` plus `SELECT, INSERT, UPDATE, DELETE` (except `audit_events`, which gets only `SELECT, INSERT` — `REVOKE UPDATE, DELETE`) on tenant tables.
   - Migrations execute as `meridian_admin` (owner). Application runtime (`Api`, `Worker`, `Host.AllInOne`) and RLS isolation tests connect as `meridian_app`.
2. **Fail-Closed Tenant Function:**
   ```sql
   CREATE OR REPLACE FUNCTION meridian_current_tenant_id()
   RETURNS uuid
   LANGUAGE sql
   STABLE
   AS $$
       SELECT NULLIF(current_setting('app.tenant_id', true), '')::uuid;
   $$;
   ```
   - Returns `NULL` if `app.tenant_id` is unset or `''`, so RLS comparisons `tenant_id = meridian_current_tenant_id()` evaluate to `NULL`/false and fail closed without throwing invalid-UUID cast errors.
3. **Transaction-Scoped Tenant Setting:**
   - `ITenantDbSession` / `TenantDbSessionFactory` opens an `NpgsqlConnection`, calls `BeginTransactionAsync`, rejects `Guid.Empty`, and executes:
     `SELECT set_config('app.tenant_id', @tenantId, true)`
     (NEVER `SET LOCAL app.tenant_id = @tenantId`, because PostgreSQL `SET LOCAL` does not support bind parameters).

### 4.2 Tenant-Owned Tables (All 8 Tables)
Every table below MUST include `tenant_id uuid NOT NULL`, `ALTER TABLE ... ENABLE ROW LEVEL SECURITY`, `ALTER TABLE ... FORCE ROW LEVEL SECURITY`, and:
```sql
CREATE POLICY tenant_isolation ON <table_name>
    USING (tenant_id = meridian_current_tenant_id())
    WITH CHECK (tenant_id = meridian_current_tenant_id());
```

1. `workflow_definitions`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `definition_key text NOT NULL`
   - `version integer NOT NULL`
   - `status text NOT NULL` (`'Draft'`, `'Published'`, `'Archived'`)
   - `execution_json jsonb NOT NULL`
   - `canvas_json jsonb NOT NULL DEFAULT '{}'::jsonb`
   - `created_by text NOT NULL`
   - `created_at timestamptz NOT NULL DEFAULT now()`
   - `published_at timestamptz NULL`
   - `UNIQUE (tenant_id, definition_key, version)`
   - DB trigger preventing updates to `execution_json` (or `definition_key`/`version`) once `status = 'Published'`.
2. `workflow_runs`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `definition_key text NOT NULL`
   - `definition_version integer NOT NULL`
   - `status text NOT NULL` (`'Pending'`, `'Running'`, `'Suspended'`, `'Completed'`, `'Failed'`)
   - `current_node_id text NULL`
   - `input_json jsonb NOT NULL DEFAULT '{}'::jsonb`
   - `state_json jsonb NOT NULL DEFAULT '{}'::jsonb`
   - `started_by text NOT NULL`
   - `traceparent text NULL`
   - `created_at timestamptz NOT NULL DEFAULT now()`
   - `updated_at timestamptz NOT NULL DEFAULT now()`
   - `completed_at timestamptz NULL`
   - `row_version integer NOT NULL DEFAULT 1`
3. `workflow_steps`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `run_id uuid NOT NULL REFERENCES workflow_runs(id) ON DELETE CASCADE`
   - `node_id text NOT NULL`
   - `node_type text NOT NULL`
   - `status text NOT NULL` (`'Pending'`, `'Running'`, `'Suspended'`, `'Succeeded'`, `'Failed'`, `'Retrying'`)
   - `attempt integer NOT NULL DEFAULT 1`
   - `idempotency_key text NOT NULL`
   - `input_json jsonb NULL`
   - `output_json jsonb NULL`
   - `error_message text NULL`
   - `next_retry_at timestamptz NULL`
   - `assigned_roles text[] NOT NULL DEFAULT '{}'`
   - `form_key text NULL`
   - `form_version integer NULL`
   - `started_at timestamptz NULL`
   - `completed_at timestamptz NULL`
   - `UNIQUE (tenant_id, run_id, node_id, attempt)`
   - `UNIQUE (tenant_id, idempotency_key)`
4. `form_definitions`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `form_key text NOT NULL`
   - `version integer NOT NULL`
   - `json_schema jsonb NOT NULL`
   - `ui_schema jsonb NOT NULL DEFAULT '{}'::jsonb`
   - `created_by text NOT NULL`
   - `created_at timestamptz NOT NULL DEFAULT now()`
   - `UNIQUE (tenant_id, form_key, version)`
5. `form_submissions`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `form_key text NOT NULL`
   - `form_version integer NOT NULL`
   - `run_id uuid NULL REFERENCES workflow_runs(id) ON DELETE SET NULL`
   - `step_id uuid NULL REFERENCES workflow_steps(id) ON DELETE SET NULL`
   - `data_json jsonb NOT NULL`
   - `submitted_by text NOT NULL`
   - `submitted_roles text[] NOT NULL DEFAULT '{}'`
   - `created_at timestamptz NOT NULL DEFAULT now()`
6. `outbox_messages`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `message_type text NOT NULL`
   - `routing_key text NOT NULL`
   - `payload_json jsonb NOT NULL`
   - `traceparent text NULL`
   - `tracestate text NULL`
   - `status text NOT NULL DEFAULT 'Pending'` (`'Pending'`, `'Processing'`, `'Published'`, `'DeadLetter'`)
   - `attempts integer NOT NULL DEFAULT 0`
   - `available_at timestamptz NOT NULL DEFAULT now()`
   - `locked_until timestamptz NULL`
   - `locked_by text NULL`
   - `last_error text NULL`
   - `created_at timestamptz NOT NULL DEFAULT now()`
   - `published_at timestamptz NULL`
   - Partial index: `CREATE INDEX ix_outbox_pending ON outbox_messages (available_at, created_at) WHERE status IN ('Pending', 'Processing');`
7. `inbox_processed`:
   - `tenant_id uuid NOT NULL`
   - `message_id uuid NOT NULL`
   - `consumer_name text NOT NULL`
   - `processed_at timestamptz NOT NULL DEFAULT now()`
   - `PRIMARY KEY (tenant_id, message_id)`
8. `audit_events`:
   - `id uuid PRIMARY KEY`
   - `tenant_id uuid NOT NULL`
   - `run_id uuid NULL`
   - `event_type text NOT NULL`
   - `actor_subject text NOT NULL`
   - `actor_roles text[] NOT NULL DEFAULT '{}'`
   - `traceparent text NULL`
   - `payload_json jsonb NOT NULL`
   - `created_at timestamptz NOT NULL DEFAULT now()`
   - Append-only DB trigger forbidding `UPDATE` and `DELETE` (`RAISE EXCEPTION 'audit_events is append-only'`) + `REVOKE UPDATE, DELETE ON audit_events FROM meridian_app`.

### 4.3 Outbox Relay `SECURITY DEFINER` Functions
Owned by `meridian_admin`, `EXECUTE` granted to `meridian_app`, `SET search_path = public, pg_temp`:
- `meridian_claim_outbox_batch(p_batch_size int, p_worker_id text, p_lock_seconds int)`:
  Claims due rows (`status = 'Pending' AND available_at <= now()`, or expired `'Processing'` locks `locked_until < now()`) using `FOR UPDATE SKIP LOCKED`, updates them to `status = 'Processing'`, `locked_by = p_worker_id`, `locked_until = now() + make_interval(secs => p_lock_seconds)`, `attempts = attempts + 1`, and returns the claimed rows. Direct `SELECT` on `outbox_messages` by `meridian_app` remains strictly RLS-isolated.
- `meridian_mark_outbox_published(p_tenant_id uuid, p_id uuid)`:
  Sets `status = 'Published'`, `published_at = now()`, `locked_until = NULL`, `locked_by = NULL`.
- `meridian_mark_outbox_retry(p_tenant_id uuid, p_id uuid, p_error text, p_delay_seconds int, p_max_attempts int)`:
  Marks `'DeadLetter'` if `attempts >= p_max_attempts`, else resets to `'Pending'` with `available_at = now() + make_interval(secs => p_delay_seconds)`, `last_error = p_error`, `locked_until = NULL`, `locked_by = NULL`.

### 4.4 Migration Runner
- `PostgresMigrationRunner` reads embedded `.sql` resources in lexical order, acquires an advisory lock (`pg_advisory_lock`), creates `schema_migrations(version text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())`, and runs unapplied migrations in transactions.

---

## 5. Plugin SDK (`Meridian.Abstractions`) & Lean DAG Engine (`Meridian.Engine`)

### 5.1 `Meridian.Abstractions`
- Dependencies: `Microsoft.Extensions.DependencyInjection.Abstractions` only.
- `ActorContext(string Subject, IReadOnlyList<string> Roles, string? DisplayName)`
- `ActivityContext(Guid TenantId, ActorContext Actor, Guid RunId, string NodeId, string StepIdempotencyKey, int Attempt, string? TraceParent)`
- `ActivityResult` (non-generic) & `ActivityResult<TOutput>`:
  - `Succeeded(TOutput output)`
  - `Suspend(string? reason = null)`
  - `RetryAfter(TimeSpan delay, string? reason = null)`
  - `Fail(string errorMessage)`
- `[ActivityMetadata(Key = ..., DisplayName = ..., Category = ...)]` (`AttributeUsage(AttributeTargets.Class, Inherited = false)`)
- `IWorkflowActivity` (untyped internal/engine bridge: `Task<ActivityResult<JsonElement>> ExecuteJsonAsync(JsonElement input, ActivityContext context, CancellationToken ct)`)
- `WorkflowActivity<TInput, TOutput> : IWorkflowActivity` (deserializes `JsonElement` to `TInput`, calls `ExecuteAsync(TInput, ActivityContext, CancellationToken)`, serializes `TOutput` to `JsonElement` using camelCase `System.Text.Json`).
- `ActivityDescriptor`: `Key`, `DisplayName`, `Category`, `JsonNode InputSchema`, `JsonNode OutputSchema` generated at startup via .NET 10 `System.Text.Json.Schema.JsonSchemaExporter.GetJsonSchemaAsNode(...)`.
- `IActivityRegistry` & `IServiceCollection AddMeridianActivity<TActivity>(this IServiceCollection services)`.

### 5.2 `Meridian.Engine` (~1,500–2,000 LOC target)
- Strict separation: `WorkflowDefinitionDocument` holds `DefinitionKey`, `Version`, `WorkflowExecutionGraph Execution`, and opaque `JsonElement Canvas`. Engine never inspects `Canvas`.
- Node types: `"human.form"` (`formKey`, `formVersion`, `assigneeRoles`, optional `inputMap` for upstream field pre-fill), `"activity"` (`activityKey`, `inputMap`, `retry: { maxAttempts, backoffSeconds }`), and `"transform"` (`outputMap: Record<string, string>` for pure sandboxed Jint data shaping).
- Edge model: `From`, `To`, optional `When` expression.
- `WorkflowDagValidator`:
  - Non-empty `EntryNodeId` present in `Nodes`.
  - All edge `From`/`To` exist in `Nodes`.
  - Cycle detection via 3-color DFS (`White/Gray/Black`).
  - Reachability check from `EntryNodeId` (no orphan/unreachable nodes).
  - Node-type field checks (`human.form` requires `formKey`/`formVersion` and valid `inputMap` entries if provided; `activity` requires `activityKey`; `transform` requires non-empty `outputMap` with non-whitespace keys and expression values).
- `SandboxedExpressionEvaluator` (`Jint`):
  - `Options`: `MaxStatements(500)`, `LimitMemory(4_000_000)`, `TimeoutInterval(TimeSpan.FromMilliseconds(50))`, `Strict()`, CLR interop disabled (`AllowClr(false)` / default disabled).
  - Context `{ input, steps, actor, tenant }` converted from JSON/DTOs into plain JS objects and recursively `Object.freeze`d so expressions cannot mutate engine state.
  - Supports evaluating boolean `when` conditions, activity `inputMap` mappings, `human.form` pre-fill `inputMap` mappings, and pure `transform` `outputMap` expressions.
- `WorkflowExecutionEngine`:
  - Version-pinned runs: snapshots `(DefinitionKey, Version)` on `WorkflowRun`.
  - Run statuses: `Pending`, `Running`, `Suspended`, `Completed`, `Failed`.
  - Step statuses: `Pending`, `Running`, `Suspended`, `Succeeded`, `Failed`, `Retrying`.
  - `human.form`: evaluates optional `inputMap` via `SandboxedExpressionEvaluator` into immutable `workflow_steps.input_json` (`step.Input`, emitting `ExpressionEvaluated` with `kind: "prefillInputMap"`) before suspending with `assigned_roles` and status `Suspended`; on resume, validates actor has at least one `assigneeRoles` (unless `assigneeRoles` is empty), records the authoritative human submission into `steps.<nodeId>.output`, and advances along matching outgoing edges.
  - `transform`: evaluates `outputMap` via `SandboxedExpressionEvaluator` into a new immutable `steps.<nodeId>.output` (never mutating prior steps, preserving regulatory audit trails), emits `ExpressionEvaluated` (`kind: "transform"`) + `StepSucceeded`, and advances outgoing edges.
  - `activity`: resolves `inputMap` via `SandboxedExpressionEvaluator`, invokes `IActivityRegistry` activity with deterministic `StepIdempotencyKey = $"{runId}:{nodeId}:{attempt}"`, handles `Succeeded`, `Suspend`, `RetryAfter` (honoring `TimeProvider` and `retry.maxAttempts` / `backoffSeconds`), and `Fail`.
  - Emits structured audit events for run creation, state transitions, `Jint` evaluations, form submissions, and activity outcomes.

### 5.3 `Meridian.Testing`
- In-memory `WorkflowTestHarness` (no Docker) wiring `WorkflowExecutionEngine`, in-memory state/audit stores, fake `TimeProvider`, and activity registration.

---

## 6. Headless Form Engine (`Meridian.Forms`)

- **Dual-Schema Contract:** `FormDefinition(string FormKey, int Version, JsonElement JsonSchema, JsonElement UiSchema)`.
- **`FormPayloadSanitizer` (Anti-Mass-Assignment):**
  - Runs BEFORE validation and persistence.
  - Recursively traverses submitted `JsonElement` alongside `json_schema` (Draft 2020-12).
  - Resolves local `$ref` pointers (e.g., `#/$defs/Address`).
  - Strips any object property not declared in schema `properties` (unless `additionalProperties` explicitly permits declared schema, or strictly strip undeclared properties when `properties` is present — spec requires stripping undeclared properties!).
  - Evaluates `x-write-roles` (string array): if present on a property schema, strips the property if caller's roles have no case-insensitive intersection with `x-write-roles`.
  - Traverses nested objects and arrays (`items` / `prefixItems`), returning sanitized `JsonElement` and `IReadOnlyList<string> StrippedPaths` (JSON Pointers).
- **`FormValidator` (`JsonSchema.Net`):**
  - Validates sanitized payload against `json_schema` (Draft 2020-12).
  - Extracts leaf errors with RFC 6901 JSON Pointer paths (e.g. `/companyName`, `/directors/0/taxId`) into RFC 9457 `ProblemDetails` (`status: 422`, `title: "Form validation failed"`, `errors` extension dictionary).
- **`FormPayloadRedactor` (Read RBAC):**
  - Recursively traverses stored `JsonElement` against `json_schema` (resolving `#/$defs/...`, nested objects, arrays).
  - Evaluates `x-read-roles`: if caller's roles do not intersect `x-read-roles` (case-insensitive), replaces the value with `"[REDACTED]"` (or omits the property when `RedactionMode.Omit` or `"x-redact-mode": "omit"`).
  - Never mutates stored JSON; produces redacted JSON prior to HTTP serialization.

---

## 7. OIDC Auth, RabbitMQ v7+, Hosts, Sample & React Flow Adapter

### 7.1 `Meridian.Auth.Oidc` & `Meridian.Auth.DevStub`
- `Meridian.Auth.Oidc`:
  - Binds `MeridianOidcOptions` (`Authority`, `Audience`, `RequireHttpsMetadata`, `ClaimMapping`: `TenantId`, `Subject`, `Roles`, `DisplayName`).
  - Configures ASP.NET Core `JwtBearerDefaults.AuthenticationScheme`.
  - `ICurrentActorAccessor` extracts `TenantId` (`Guid`), `Subject`, `Roles`, `DisplayName` strictly from validated `ClaimsPrincipal` claims — never from headers or request bodies.
- `Meridian.Auth.DevStub` (Development ONLY):
  - Generates ephemeral 2048-bit RSA keypair on startup.
  - Serves `/.well-known/openid-configuration`, `/.well-known/jwks.json`, and `POST /dev/token`.
  - Preset personas:
    - `tenant-a:submitter` -> `tenantId = 11111111-1111-1111-1111-111111111111`, `roles = ["procurement.analyst"]`
    - `tenant-a:approver` -> `tenantId = 11111111-1111-1111-1111-111111111111`, `roles = ["risk.officer", "procurement.analyst"]`
    - `tenant-b:admin` -> `tenantId = 22222222-2222-2222-2222-222222222222`, `roles = ["tenant.admin"]`

### 7.2 `Meridian.Messaging.RabbitMq`
- Uses `RabbitMQ.Client` v7+ async APIs (`ConnectionFactory.CreateConnectionAsync`, `CreateChannelAsync`, `BasicPublishAsync`, `AsyncEventingBasicConsumer`, `BasicAckAsync`, `BasicNackAsync`).
- Topology: durable topic exchange `meridian.events`, DLX `meridian.dlx`, main queue `meridian.workflow.steps` with `x-dead-letter-exchange: meridian.dlx`, DLQ `meridian.workflow.steps.dlq`.
- Propagates W3C `traceparent` / `tracestate` in AMQP headers (`ActivityContext` extraction/injection).

### 7.3 Hosts & `vendor-onboarding` Sample
- `Meridian.Api`: Minimal APIs + OpenAPI + ProblemDetails + OTel tracing:
  - `GET /health`
  - `GET /api/v1/activities`
  - `POST /api/v1/workflows`, `POST /api/v1/workflows/{key}/versions/{version}/publish`, `GET /api/v1/workflows/{key}/versions/{version}`
  - `POST /api/v1/forms`, `GET /api/v1/forms`, `GET /api/v1/forms/{key}/versions/{version}`
  - `POST /api/v1/runs`, `GET /api/v1/runs/{runId}`, `GET /api/v1/runs/{runId}/audit`
  - `POST /api/v1/runs/{runId}/tasks/{nodeId}/submit` (atomic transaction: sanitize -> validate -> persist `form_submissions` -> resume `human.form` -> enqueue `outbox_messages` -> record `audit_events`)
  - `GET /api/v1/submissions/{id}` (fetches submission under tenant RLS and applies `FormPayloadRedactor` for caller roles before serialization)
- `Meridian.Worker`:
  - `OutboxRelayService`: polls `meridian_claim_outbox_batch` (`SKIP LOCKED`), publishes via RabbitMQ with `traceparent`, marks published or retry/dead-letter.
  - `WorkflowStepConsumerService`: consumes RabbitMQ step messages, extracts `traceparent` parent `ActivityContext`, opens tenant-scoped transaction (`SET LOCAL`), checks/inserts `inbox_processed`, executes `WorkflowExecutionEngine`, writes next `outbox_messages` + `audit_events`, commits, acks.
- `Meridian.Host.AllInOne`:
  - Runs `Meridian.Api` + `Meridian.Worker` + `Meridian.Auth.DevStub` (strictly when `app.Environment.IsDevelopment()`).
  - Seeds sample `vendor-onboarding` workflow (`intake_form` -> `sanctions_check` -> `exec_approval` when `riskScore >= 70`), `vendor-profile` and `risk-signoff` Dual-Schema forms (including `x-write-roles` and `x-read-roles` fields), and registers `SanctionsCheckActivity`.

### 7.4 `packages/designer-reactflow` (MIT)
- `LICENSE` (MIT), `package.json`, `tsconfig.json`, `src/contracts.ts`, `src/adapter.ts` (`toReactFlow` / `fromReactFlow`), `src/index.ts`.
- Preserves strict separation: node data holds `execution` config; `canvas` owns `viewport` and node `position`.

### 7.5 `tests/Meridian.Integration.Tests`
- Uses Testcontainers (`Testcontainers.PostgreSql` + `Testcontainers.RabbitMq`) with optional `MERIDIAN_TEST_POSTGRES` / `MERIDIAN_TEST_RABBITMQ` env overrides.
- Proves:
  1. **RLS Isolation:** Tenant A (`meridian_app`) cannot read or mutate Tenant B's runs, steps, or form submissions.
  2. **End-to-End Outbox Execution:** Submitting `intake_form` with undeclared/unauthorized properties strips them before persistence, commits state + outbox atomically, publishes through RabbitMQ, executes `SanctionsCheckActivity` in Worker, evaluates `Jint` edge (`riskScore >= 70`), and suspends on `exec_approval`.
  3. **RBAC Field Redaction:** Fetching the persisted submission as a lower-privileged role redacts fields guarded by `x-read-roles` to `"[REDACTED]"` before serialization.
