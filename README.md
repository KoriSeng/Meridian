# Meridian

**Meridian** is an Apache 2.0-licensed, headless, OIDC-agnostic workflow and form execution engine for enterprise and regulated domains on **.NET 10**, **PostgreSQL 18**, and **RabbitMQ**, paired with an MIT-licensed React Flow designer adapter (`@meridian/designer-reactflow`).

## Key Architecture Highlights

- **PostgreSQL 18 Multi-Tenant Isolation (Forced RLS):** Every tenant-owned table enforces `ENABLE ROW LEVEL SECURITY` and `FORCE ROW LEVEL SECURITY` via a fail-closed `meridian_current_tenant_id()` function and transaction-scoped `set_config('app.tenant_id', ...)` executed under the non-superuser `meridian_app` role.
- **Transactional Outbox & Idempotent Inbox:** Workflow transitions and `outbox_messages` commit in the same ACID transaction. `Meridian.Worker` claims batches via `SECURITY DEFINER` `FOR UPDATE SKIP LOCKED` functions, relays over `RabbitMQ.Client` v7+, and deduplicates deliveries via `inbox_processed(tenant_id, message_id)`.
- **Lean JSON DAG Engine (`Meridian.Engine`, ~1.8k LOC):** Strict separation between engine-owned `execution` graphs and opaque designer-owned `canvas` JSON. Published definitions are immutable and runs pin `(definition_key, definition_version)` at creation time.
- **Hardened `Jint` Expression Sandbox:** Edge `when` conditions and `inputMap` transforms run in a `Jint` engine with `MaxStatements=500`, `LimitMemory=4_000_000`, `TimeoutInterval=50ms`, strict mode, CLR interop disabled, string compilation disabled, and a recursively frozen `{ input, steps, actor, tenant }` context.
- **Typed Plugin SDK (`Meridian.Abstractions`):** Author strongly typed `WorkflowActivity<TInput, TOutput>` plugins with `[ActivityMetadata]` and auto-generated camelCase JSON Schemas via .NET 10 `JsonSchemaExporter`.
- **Dual-Schema Headless Forms (`Meridian.Forms`):** Draft 2020-12 validation via `JsonSchema.Net` returning RFC 9457 `ProblemDetails` with JSON Pointer paths, recursive anti-mass-assignment stripping (`x-write-roles` + undeclared fields) before persistence, and server-side RBAC field redaction (`x-read-roles` -> `"[REDACTED]"` or omit) before serialization.
- **OIDC-Agnostic Auth & DevStub:** Pure JWT Bearer validation with configurable claim mapping (`Meridian.Auth.Oidc`), plus a Development-only OIDC discovery/JWKS/token issuer (`Meridian.Auth.DevStub`) with preset personas (`tenant-a:submitter`, `tenant-a:approver`, `tenant-b:admin`).
- **Observability & Auditability:** Append-only `audit_events` table protected by database triggers and W3C `traceparent` propagation from API -> Outbox -> RabbitMQ -> Worker spans.

## Repository Structure & Licenses

| Path | Purpose | License |
| :--- | :--- | :--- |
| `src/Meridian.Abstractions` | Zero-dependency plugin SDK & message contracts | Apache 2.0 |
| `src/Meridian.Engine` | Lean JSON DAG validator, state machine, `Jint` sandbox | Apache 2.0 |
| `src/Meridian.Forms` | Dual-schema validator, mass-assignment stripper, RBAC redactor | Apache 2.0 |
| `src/Meridian.Auth.Oidc` | OIDC/OAuth 2.1 JWT Bearer + claim mapper | Apache 2.0 |
| `src/Meridian.Auth.DevStub` | Development-only JWKS + `/dev/token` persona minter | Apache 2.0 |
| `src/Meridian.Persistence.Postgres` | SQL migrations, RLS session wrapper, `SKIP LOCKED` outbox | Apache 2.0 |
| `src/Meridian.Messaging.RabbitMq` | Async `RabbitMQ.Client` v7+ publisher & consumer host | Apache 2.0 |
| `src/Meridian.Api` | Stateless Minimal APIs + OpenAPI + ProblemDetails | Apache 2.0 |
| `src/Meridian.Worker` | Background outbox relay + DAG step consumer | Apache 2.0 |
| `src/Meridian.Host.AllInOne` | Local dev host (API + Worker + DevStub + `vendor-onboarding` sample) | Apache 2.0 |
| `src/Meridian.Testing` | In-memory `WorkflowTestHarness` (no Docker required) | Apache 2.0 |
| `tests/*` | Engine, Forms, and Testcontainers Integration test suites | Apache 2.0 |
| `packages/designer-reactflow` | TypeScript contract types & React Flow adapter | **MIT** |

## Quickstart

### 1. Build & Run Unit Tests (No Docker Required)

```powershell
dotnet build Meridian.sln
dotnet test tests/Meridian.Engine.Tests/Meridian.Engine.Tests.csproj
dotnet test tests/Meridian.Forms.Tests/Meridian.Forms.Tests.csproj
npm --prefix packages/designer-reactflow install
npm --prefix packages/designer-reactflow run typecheck
```

### 2. Run Full Stack Locally (PostgreSQL 18 + RabbitMQ + AllInOne Host)

```powershell
docker compose -f deploy/docker-compose.yml up -d
dotnet run --project src/Meridian.Host.AllInOne
```

In Development, `Meridian.Host.AllInOne` runs database migrations, seeds the `vendor-onboarding` workflow (`vendor-profile` and `risk-signoff` forms + `SanctionsCheckActivity`), and exposes `POST /dev/token`.

### 3. Run Integration Tests (Docker or External Postgres/RabbitMQ)

```powershell
dotnet test tests/Meridian.Integration.Tests/Meridian.Integration.Tests.csproj
```

*(Optionally set `MERIDIAN_TEST_POSTGRES` and `MERIDIAN_TEST_RABBITMQ` to target existing instances instead of Testcontainers.)*

## Companion UI Showcase

See [KoriSeng/Meridian-Demo](https://github.com/KoriSeng/Meridian-Demo) for an interactive React Flow workflow designer, Dual-Schema form runner, RBAC redaction inspector, and audit trace viewer wired to Meridian (with both Offline Demo and Live API modes).
