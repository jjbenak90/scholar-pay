# ScholarPay

[![CI](https://github.com/jjbenak90/scholar-pay/actions/workflows/ci.yml/badge.svg)](https://github.com/jjbenak90/scholar-pay/actions/workflows/ci.yml)
[![CD Containers](https://github.com/jjbenak90/scholar-pay/actions/workflows/cd-containers.yml/badge.svg)](https://github.com/jjbenak90/scholar-pay/actions/workflows/cd-containers.yml)
[![CodeQL](https://github.com/jjbenak90/scholar-pay/actions/workflows/codeql.yml/badge.svg)](https://github.com/jjbenak90/scholar-pay/actions/workflows/codeql.yml)
[![Release Please](https://github.com/jjbenak90/scholar-pay/actions/workflows/release-please.yml/badge.svg)](https://github.com/jjbenak90/scholar-pay/actions/workflows/release-please.yml)
![.NET 10](https://img.shields.io/badge/.NET-10.0_LTS-512BD4?logo=dotnet&logoColor=white)
![Angular 22](https://img.shields.io/badge/Angular-22-DD0031?logo=angular&logoColor=white)
![MongoDB 7](https://img.shields.io/badge/MongoDB-7_Replica_Set-47A248?logo=mongodb&logoColor=white)
![RabbitMQ 4](https://img.shields.io/badge/RabbitMQ-4_MassTransit-FF6600?logo=rabbitmq&logoColor=white)
![OpenTelemetry](https://img.shields.io/badge/OpenTelemetry-OTLP-425CC7?logo=opentelemetry&logoColor=white)
![WCAG 2.2 AA](https://img.shields.io/badge/Accessibility-WCAG_2.2_AA-0B6E4F)

**ScholarPay** is a full-stack K-12 & Higher-Ed tuition payment, settlement reconciliation, and chaos-engineering platform built with **.NET 10**, **Angular 22**, **MongoDB 7** (`rs0` ACID transactions), **RabbitMQ + MassTransit**, **SignalR**, and vendor-neutral **OpenTelemetry (OTLP)**.

It demonstrates production-grade regulated-payments engineering end to end: strict idempotency, transactional outbox messaging, Polly resilience with Dead-Letter Queue (DLQ) triage, constant-time HMAC-SHA256 webhook verification, automated ledger-versus-gateway reconciliation, immutable compliance auditing, live chaos injection, and cross-engine WCAG 2.2 AA accessibility verified with NVDA.

---

## Key Engineering Highlights

- **PCI-Conscious & PII-Safe by Design:** Never accepts, persists, or logs raw PAN, CVV, or bank account/routing numbers—only synthetic processor tokens (`tok_card_*`, `tok_ach_*`) and masked `last4` suffixes. All structured logs route sensitive attributes through `PiiRedactor`.
- **Exact Integer-Cent Arithmetic:** Every monetary amount across C# (`long *Cents`), MongoDB documents, API contracts, and Angular (`number` + `CentsPipe`) uses integer cents—never `float` or `double`.
- **Mandatory Idempotency & Replay Protection:** Every `POST /api/payments` requires an `Idempotency-Key` backed by unique MongoDB compound indexes `(PayerId, IdempotencyKey)` and `(PayerId, IdempotencyKey, RequestHash)`. Identical retries return the original cached payment (`200 OK` + `X-Idempotent-Replay: true`); reusing a key with a modified payload returns `409 Conflict`.
- **MongoDB Transactional Outbox:** Payment records, idempotency entries, and `PaymentRequested` outbox events commit atomically inside a single MongoDB `rs0` multi-document transaction—preventing dual-write drift between database state and RabbitMQ.
- **Resilience & DLQ Triage:** `Payments.Worker` calls `Gateway.Mock` through `Microsoft.Extensions.Http.Resilience` (Polly exponential backoff with jitter, attempt/total timeouts, and circuit breaker). Exhausted faults route to the RabbitMQ DLQ and surface as `DLQ_FAILURE` exceptions for audited replay.
- **Constant-Time Webhook Security:** `Reconciliation.Api` verifies `X-ScholarPay-Signature` (HMAC-SHA256 over the raw request body) using `CryptographicOperations.FixedTimeEquals` before ingesting any settlement.
- **Automated Reconciliation & Immutable Audit Log:** Detects `MISSING_SETTLEMENT`, `DUPLICATE_CHARGE`, `AMOUNT_MISMATCH`, `ORPHAN_SETTLEMENT`, and `DLQ_FAILURE` anomalies with a side-by-side Internal Ledger vs. Gateway Settlement JSON Diff Drawer. Every chaos change, sweep, replay, resolve, and dismiss action appends an immutable `AuditEntry` recording actor, UTC timestamp, `traceId`, and compliance reason code.
- **WCAG 2.2 AA & NVDA-Verified Angular 22 SPA:** Built with standalone `OnPush` components, Signals, Tailwind CSS v4, and five domain-agnostic accessible UI primitives (`StatusBadge`, `SegmentedControl`, `ToggleSwitch`, `Drawer`, `ScrollableRegion`) isolated via ESLint boundary rules and audited across Chromium, Firefox, WebKit, and Mobile Chrome.

---

## System Architecture

```mermaid
flowchart LR
    Web["Angular 22 SPA (Nginx :4200)"]
    Billing["Billing.Api (.NET 10 :5001)"]
    Mongo[("MongoDB 7 rs0 (:27017)")]
    Rabbit[["RabbitMQ 4 (:5672)"]]
    Worker["Payments.Worker (.NET 10)"]
    Gateway["Gateway.Mock (.NET 10 :5003)"]
    Recon["Reconciliation.Api (.NET 10 :5002)"]
    Otel["OTLP Receiver (Aspire :18888 / Grafana LGTM :3000)"]

    Web -->|"REST + Idempotency-Key"| Billing
    Web -.->|"SignalR /hubs/payments"| Billing
    Web -->|"Admin Chaos, Exceptions & Audit"| Recon
    Billing -->|"ACID Tx: Payment + Outbox"| Mongo
    Billing -->|"Outbox Publisher: PaymentRequested"| Rabbit
    Rabbit -->|"Consume PaymentRequested"| Worker
    Worker -->|"Polly Retry + Circuit Breaker"| Gateway
    Worker -->|"PaymentSucceeded / PaymentFailed / DLQ"| Rabbit
    Rabbit -->|"Update Status & Push SignalR"| Billing
    Rabbit -->|"Record Internal Ledger"| Recon
    Gateway -->|"HMAC-SHA256 Settlement Webhook"| Recon
    Recon -->|"Ledger, Settlements, Exceptions & Audit"| Mongo
    Recon -->|"Proxy Chaos Settings"| Gateway
    Billing -.->|"OTLP Traces, Metrics & Logs"| Otel
    Worker -.->|"OTLP Traces, Metrics & Logs"| Otel
    Gateway -.->|"OTLP Traces, Metrics & Logs"| Otel
    Recon -.->|"OTLP Traces, Metrics & Logs"| Otel
```

### Services & Ports

| Service | Container / Project | Host Port | Health / UI Endpoint | Responsibility |
| :--- | :--- | :--- | :--- | :--- |
| **Web SPA** | `scholarpay-web` (`apps/web`) | `4200` | `GET /healthz` | Family Portal, Admin Plans & Autopay, Chaos & Reconciliation Hub |
| **Billing API** | `scholarpay-billing-api` (`src/ScholarPay.Billing.Api`) | `5001` | `GET /health`, `GET /health/ready` | Institutions, payment plans, enrollments, tokenized methods, idempotent payments, outbox publisher, SignalR hub |
| **Reconciliation API** | `scholarpay-reconciliation-api` (`src/ScholarPay.Reconciliation.Api`) | `5002` | `GET /health`, `GET /health/ready` | HMAC webhook ingestion, internal ledger, reconciliation sweep engine, audited triage, Chaos proxy, immutable audit log |
| **Gateway Mock** | `scholarpay-gateway-mock` (`src/ScholarPay.Gateway.Mock`) | `5003` | `GET /health` | Simulated payment processor with live Chaos settings (503s, latency, duplicate/dropped webhooks, cent drift) |
| **Payments Worker** | `scholarpay-payments-worker` (`src/ScholarPay.Payments.Worker`) | — | Process check | MassTransit consumer for `PaymentRequested`, Polly resilient gateway client, DLQ fault consumer, Autopay scheduler |
| **MongoDB 7** | `scholarpay-mongodb` (`mongo:7`) | `27017` | `rs.status()` | Single-node replica set (`rs0`) backing `scholarpay_billing` and `scholarpay_reconciliation` |
| **RabbitMQ 4** | `scholarpay-rabbitmq` (`rabbitmq:4-management`) | `5672` / `15672` | `http://localhost:15672` | Event broker & `*_error` DLQs (`guest` / `guest`) |
| **Aspire Dashboard** | `scholarpay-aspire-dashboard` | `18888` / `4317` | `http://localhost:18888` | Default free local OTLP traces, metrics, and structured logs UI |
| **Grafana LGTM** *(optional)* | `scholarpay-grafana-lgtm` | `3000` / `14317` | `http://localhost:3000` | Optional free Prometheus + Tempo + Loki + Grafana stack with auto-provisioned dashboard and alert rules |

---

## Quick Start (One-Command Docker Compose)

**Prerequisites:** Docker Desktop (with Compose v2). No local .NET or Node SDK is required to run the containerized stack.

```powershell
# Build and start the entire 8-container stack (with .NET Aspire Dashboard)
docker compose -f infra/docker-compose.yml up -d --build

# Verify all 8 containers reach Up (healthy)
docker compose -f infra/docker-compose.yml ps
```

Open:

- **ScholarPay SPA:** `http://localhost:4200`
- **.NET Aspire Dashboard (Traces, Metrics & Logs):** `http://localhost:18888`
- **RabbitMQ Management UI:** `http://localhost:15672` (`guest` / `guest`)

To stop everything (add `-v` to wipe the MongoDB volume for a fresh seeded state):

```powershell
docker compose -f infra/docker-compose.yml down
```

---

## Observability (Zero-Code-Change OTLP Switching)

Every backend service registers `AddScholarPayObservability(...)` in [`src/ScholarPay.Shared/Observability/ObservabilityExtensions.cs`](src/ScholarPay.Shared/Observability/ObservabilityExtensions.cs) to emit standard OpenTelemetry (OTLP) distributed traces, custom business metrics, and trace-correlated Serilog JSON logs.

### Option 1: Free `.NET Aspire Dashboard` (Default)

Included automatically in `infra/docker-compose.yml` at `http://localhost:18888` — zero accounts, zero configuration.

### Option 2: Free Full-Stack `Grafana LGTM` (Prometheus + Tempo + Loki + Grafana)

Layer the Grafana override to switch all four `.NET 10` services to `http://grafana-lgtm:4317` with zero code changes:

```powershell
docker compose -f infra/docker-compose.yml -f infra/docker-compose.grafana.yml up -d
```

- **Provisioned Dashboard:** `http://localhost:3000/d/scholarpay-overview` (9 panels, anonymous Admin enabled locally)
- **Provisioned Alert Rules:** `http://localhost:3000/alerting/list` → **ScholarPay** folder (4 Prometheus rules linked to [`docs/runbook.md`](docs/runbook.md))
- **Distributed Traces (Tempo):** `http://localhost:3000/explore` → **Tempo** → **TraceQL**: `{ resource.service.name = "ScholarPay.Payments.Worker" }` (filters out healthcheck noise to show full 4-service payment waterfalls)
- **Switch back to Aspire-only:** `docker compose -f infra/docker-compose.yml up -d --remove-orphans`

> **Production Vendor Neutrality:** Any OTLP-compatible observability backend (Datadog, Grafana Cloud, Honeycomb, New Relic, etc.) plugs in by setting `OTEL_EXPORTER_OTLP_ENDPOINT`—no application code changes required.

### Custom OpenTelemetry Business Metrics

| OTel Instrument | Prometheus Name (Grafana LGTM) | Tags / Labels | Purpose |
| :--- | :--- | :--- | :--- |
| `scholarpay.payments.attempted` | `scholarpay_payments_attempted_total` | `institution.id`, `payment.replay` | Tuition payment submissions & replays |
| `scholarpay.payments.succeeded` | `scholarpay_payments_succeeded_total` | `institution.id` | Payments settled via gateway |
| `scholarpay.payments.failed` | `scholarpay_payments_failed_total` | `institution.id`, `error.code`, `payment.dlq` | Gateway failures & RabbitMQ DLQ faults |
| `scholarpay.reconciliation.exceptions` | `scholarpay_reconciliation_exceptions_total` | `institution.id`, `exception.type` | Anomalies raised during sweeps/DLQ |
| `scholarpay.gateway.duration.ms` | `scholarpay_gateway_duration_ms_milliseconds_bucket` | `gateway.outcome` | Gateway authorization latency histogram |

---

## 5-Minute Live Demo Script

Use this walkthrough to demonstrate every architectural pillar end to end:

1. **Family Portal & Duplicate-Click Idempotency (`http://localhost:4200/family`)**
    - Click **Sign in as Family Persona** (issues a demo JWT via `POST /api/auth/demo-token`).
    - Observe Maya Rivera's seeded K-12 installment schedule (`Lincoln Prep Academy`), toggle **Autopay**, and optionally save a PCI-safe tokenized ACH method (`tok_ach_*`, masked `last4` only).
    - Click **Test Duplicate Click** — sends two identical `POST /api/payments` requests sharing one `Idempotency-Key`.
    - Confirm the green proof panel shows **Request 1: `202 Created`** and **Request 2: `200 Replayed`** for the same `PAY-*` ID (single charge only), and watch **Recent Payment Activity** transition live to **`Settled`** via SignalR.
2. **Admin Plans & Idempotent Autopay Sweep (`http://localhost:4200/admin/plans`)**
    - Switch persona to **Admin** in the top-right segmented control and navigate to **Plans & Autopay**.
    - Filter templates by **K-12** / **Higher-Ed**, create a custom plan (e.g., `$4,250.50` -> exact `425050` cents), and trigger **Run Autopay Batch Sweep** (deterministic keys `autopay-{enrollmentId}-inst-{n}` prevent duplicate sweeps).
3. **Live Chaos Injection (`http://localhost:4200/admin/reconciliation`)**
    - Navigate to **Reconciliation** and click the **Duplicate Webhook + $5 Drift** preset under **Live Chaos Simulator Controls** (top status pill flips to **Chaos Active**).
    - Return to **Family Portal** and submit another due installment (if all seeded installments were already paid, reset a due installment or recreate the DB volume via `docker compose -f infra/docker-compose.yml down -v; docker compose -f infra/docker-compose.yml up -d`).
4. **Reconciliation Sweep, Diff Drawer & Audited Triage**
    - Return to **Reconciliation** and click **Run Reconciliation Sweep**.
    - Filter the **Reconciliation Exception Queue** and click **Inspect Diff** on a newly raised `DUPLICATE_CHARGE` or `AMOUNT_MISMATCH` exception.
    - Inspect the side-by-side **Internal Ledger Snapshot** vs. **Gateway Settlement Snapshot** JSON, click **Copy Trace ID**, select a mandatory compliance reason code (e.g., `PROCESSOR_FEE_ADJUSTMENT`), add audit notes, and click **Resolve Exception** (or **Replay Payment** / **Dismiss Exception**).
    - Press `Escape` to verify focus returns cleanly to the triggering **Inspect Diff** button, then scroll to **Immutable Audit Trail** to verify the new append-only compliance record with actor, reason code, and `traceId`.
5. **Distributed Trace Correlation (Aspire or Grafana Tempo)**
    - Paste the copied `traceId` into **Aspire Dashboard** (`http://localhost:18888` → Traces) or **Grafana Tempo** (`http://localhost:3000/explore` → Tempo → TraceQL).
    - Walk through the single correlated trace spanning `ScholarPay.Billing.Api` → `ScholarPay.Payments.Worker` → `ScholarPay.Gateway.Mock` → `ScholarPay.Reconciliation.Api` (including both duplicate webhook deliveries).

---

## Local Development (Non-Docker Services + Angular Dev Server)

**Prerequisites:** `.NET 10 SDK`, `Node.js 22+` (`npm 11+`), and Docker Desktop (for MongoDB, RabbitMQ, and Aspire Dashboard).

### 1. Start Infrastructure Containers Only

```powershell
docker compose -f infra/docker-compose.yml up -d mongodb rabbitmq aspire-dashboard
```

### 2. Run the Four `.NET 10` Services (4 Terminals)

```powershell
# Terminal 1 — Billing API (:5001)
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"
dotnet run --project src/ScholarPay.Billing.Api --launch-profile http

# Terminal 2 — Reconciliation API (:5002)
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"
dotnet run --project src/ScholarPay.Reconciliation.Api --launch-profile http

# Terminal 3 — Gateway Mock (:5003)
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"
dotnet run --project src/ScholarPay.Gateway.Mock --launch-profile http

# Terminal 4 — Payments Worker
$env:OTEL_EXPORTER_OTLP_ENDPOINT = "http://localhost:4317"
dotnet run --project src/ScholarPay.Payments.Worker
```

### 3. Run the Angular 22 Dev Server

```powershell
Set-Location apps/web
npm ci
npm start
```

Open `http://localhost:4200`.

---

## REST API & SignalR Endpoint Reference

### `ScholarPay.Billing.Api` (`http://localhost:5001`)

| Method | Path | Auth | Headers / Notes |
| :--- | :--- | :--- | :--- |
| `GET` | `/health` | Anonymous | Process liveness probe |
| `GET` | `/health/ready` | Anonymous | Bounded 2s MongoDB `{ ping: 1 }` readiness probe |
| `POST` | `/api/auth/demo-token` | Anonymous | Issues HS256 demo JWT (`Family` or `Admin`) |
| `GET` | `/api/institutions` | `Family`, `Admin` | Lists K-12 & Higher-Ed institutions |
| `GET` | `/api/plans` | `Family`, `Admin` | Lists payment plan templates (`?institutionId=`) |
| `POST` | `/api/plans` | `Admin` | Creates plan template in exact integer cents |
| `GET` | `/api/enrollments` | `Family`, `Admin` | Lists student enrollments & installment schedules |
| `PATCH` | `/api/enrollments/{enrollmentId}/autopay` | `Family`, `Admin` | Toggles Autopay and default tokenized method |
| `GET` | `/api/payment-methods` | `Family`, `Admin` | Lists PCI-safe tokenized payment methods |
| `POST` | `/api/payment-methods` | `Family`, `Admin` | Saves tokenized method (`tok_card_*` / `tok_ach_*`, `last4` only) |
| `GET` | `/api/payments` | `Family`, `Admin` | Lists payments (`?enrollmentId=`) |
| `GET` | `/api/payments/{paymentId}` | `Family`, `Admin` | Fetches single payment record |
| `POST` | `/api/payments` | `Family`, `Admin` | Requires `Idempotency-Key`; returns `202` created, `200` replay (`X-Idempotent-Replay: true`), or `409` payload conflict |
| `POST` | `/api/autopay/run` | `Admin` | Triggers idempotent batch sweep for due Autopay installments |
| `WS` | `/hubs/payments` | Bearer JWT | SignalR hub pushing real-time `PaymentStatusChanged` updates |

### `ScholarPay.Reconciliation.Api` (`http://localhost:5002`)

| Method | Path | Auth | Headers / Notes |
| :--- | :--- | :--- | :--- |
| `GET` | `/health` | Anonymous | Process liveness probe |
| `GET` | `/health/ready` | Anonymous | Bounded 2s MongoDB `{ ping: 1 }` readiness probe |
| `POST` | `/api/webhooks/settlement` | HMAC-SHA256 | Requires valid `X-ScholarPay-Signature` (constant-time verified) |
| `GET` | `/api/reconciliation/summary` | `Admin` | Telemetry KPIs (matched, open/resolved counts, net cent drift, counts by type) |
| `GET` | `/api/reconciliation/exceptions` | `Admin` | Filterable queue (`?status=&exceptionType=&paymentId=`) |
| `GET` | `/api/reconciliation/exceptions/{exceptionId}` | `Admin` | Full exception record with internal & gateway JSON snapshots |
| `POST` | `/api/reconciliation/sweep` | `Admin` | Runs on-demand ledger-vs-settlement sweep & appends audit entry |
| `POST` | `/api/reconciliation/exceptions/{exceptionId}/replay` | `Admin` | Requires compliance `reasonCode`; re-queues payment & appends audit entry |
| `POST` | `/api/reconciliation/exceptions/{exceptionId}/resolve` | `Admin` | Requires compliance `reasonCode`; marks exception `Resolved` & audits |
| `POST` | `/api/reconciliation/exceptions/{exceptionId}/dismiss` | `Admin` | Requires compliance `reasonCode`; marks exception `Dismissed` & audits |
| `GET` | `/api/audit` | `Admin` | Append-only immutable audit log (`?paymentId=&limit=`) |
| `GET` | `/api/admin/chaos` | `Admin` | Proxies live Chaos Simulator settings from `Gateway.Mock` |
| `PUT` | `/api/admin/chaos` | `Admin` | Updates live Chaos Simulator settings & records `CHAOS_CONFIG_UPDATED` audit |
| `POST` | `/api/admin/chaos/reset` | `Admin` | Resets Chaos settings to healthy defaults & records audit entry |

### `ScholarPay.Gateway.Mock` (`http://localhost:5003`)

| Method | Path | Auth | Notes |
| :--- | :--- | :--- | :--- |
| `GET` | `/health` | Anonymous | Always returns `200 OK` (isolated from Chaos fault injection) |
| `POST` | `/api/charges` | Internal | Applies live Chaos rules (503/latency/drift/duplicate/drop) and emits HMAC-signed settlement webhooks |
| `GET` / `PUT` | `/api/chaos` | Internal | Reads or updates in-memory Chaos configuration |
| `POST` | `/api/chaos/reset` | Internal | Resets Chaos configuration to healthy defaults |

---

## Environment Variables Reference

Defaults are documented in [`.env.example`](.env.example) and wired into [`infra/docker-compose.yml`](infra/docker-compose.yml).

| Variable | Default (Docker Compose) | Used By | Description |
| :--- | :--- | :--- | :--- |
| `MONGO_CONNECTION_STRING` | `mongodb://mongodb:27017/scholarpay_*?replicaSet=rs0&directConnection=true` | `Billing.Api`, `Reconciliation.Api` | MongoDB replica set connection URI (supports multi-document ACID transactions) |
| `RABBITMQ_HOST` | `rabbitmq` (`localhost` locally) | `Billing.Api`, `Payments.Worker`, `Reconciliation.Api` | RabbitMQ broker hostname |
| `RABBITMQ_USER` | `guest` | `rabbitmq` + broker services | RabbitMQ username |
| `RABBITMQ_PASS` | `guest` | `rabbitmq` + broker services | RabbitMQ password |
| `JWT_SIGNING_KEY` | `ScholarPay-Dev-SigningKey-ReplaceInProduction-2026!` | `Billing.Api`, `Reconciliation.Api`, `Payments.Worker` | HS256 JWT signing key (>= 32 UTF-8 bytes; replace in production) |
| `WEBHOOK_SECRET` | `ScholarPay-Dev-WebhookSecret-ReplaceInProduction-2026!` | `Gateway.Mock`, `Reconciliation.Api` | Shared HMAC-SHA256 secret for `X-ScholarPay-Signature` |
| `GATEWAY_BASE_URL` | `http://gateway-mock:8080` | `Payments.Worker`, `Reconciliation.Api` | Base URL for `Gateway.Mock` charges and Chaos proxy |
| `BILLING_API_BASE_URL` | `http://billing-api:8080` | `Payments.Worker` | Base URL for Autopay scheduler triggers |
| `RECONCILIATION_WEBHOOK_URL` | `http://reconciliation-api:8080/api/webhooks/settlement` | `Gateway.Mock` | Outbound settlement webhook target |
| `Frontend__Origin` | `http://localhost:4200` | `Billing.Api`, `Reconciliation.Api` | Allowed CORS origin (with credentials for SignalR) |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | `http://aspire-dashboard:18889` (`http://grafana-lgtm:4317` with Grafana override) | All 4 `.NET 10` services | OTLP gRPC collector endpoint for traces, metrics, and logs |
| `OTEL_RESOURCE_ATTRIBUTES` | `deployment.environment=local,service.namespace=scholarpay` | All 4 `.NET 10` services (Grafana override) | Additional OpenTelemetry resource attributes |

---

## Testing, CI/CD Supply Chain & Accessibility

Every pull request and push to `main` runs five SHA-pinned GitHub Actions workflows: [`.github/workflows/ci.yml`](.github/workflows/ci.yml), [`.github/workflows/cd-containers.yml`](.github/workflows/cd-containers.yml), [`.github/workflows/codeql.yml`](.github/workflows/codeql.yml), [`.github/workflows/pr-guardrails.yml`](.github/workflows/pr-guardrails.yml), and [`.github/workflows/release-please.yml`](.github/workflows/release-please.yml), alongside grouped weekly dependency updates in [`.github/dependabot.yml`](.github/dependabot.yml):

### Backend Verification (`.NET 10`, from repo root)

```powershell
# Strict build (Roslyn analyzers + TreatWarningsAsErrors)
dotnet build src/ScholarPay.slnx -c Release --warnaserror

# Unit tests (xUnit, >= 38% standalone line floor) & Architecture boundary tests (NetArchTest)
dotnet test tests/ScholarPay.UnitTests/ScholarPay.UnitTests.csproj -c Release --no-build
dotnet test tests/ScholarPay.ArchTests/ScholarPay.ArchTests.csproj -c Release --no-build

# Integration tests against real MongoDB 7 + RabbitMQ containers via Testcontainers (>= 80% merged line coverage floor)
dotnet test tests/ScholarPay.IntegrationTests/ScholarPay.IntegrationTests.csproj -c Release --no-build

# NuGet vulnerability audit
dotnet list src/ScholarPay.slnx package --vulnerable --include-transitive
```

CI also runs **Stryker.NET mutation testing** (`stryker-config.json`) against security-critical contracts, HMAC signing, idempotency hashing, and PII redaction.

### Frontend Verification (`Angular 22`, from `apps/web/`)

```powershell
# Prettier check + ESLint (including primitives isolation & template a11y) + TypeScript strict checks + ESLint self-tests + Vitest V8 coverage (183 tests, ~95.6% statements)
npm run check

# Production bundle build (strict 500 kB initial budget)
npm run build

# Real-browser cross-engine Playwright + @axe-core/playwright WCAG 2.2 AA suite
# (48 tests across Chromium, Firefox, WebKit, and Mobile Chrome 390x844 + 320px reflow)
npm run test:e2e
```

### Accessibility & Domain-Agnostic UI Primitives

- **WCAG 2.2 AA & Screen-Reader Tested (NVDA):** Skip link, proper landmarks (`banner`, `navigation`, `main`, named `region`s), unconditionally mounted polite `role="status"` and assertive `role="alert"` live regions, non-color visual cues (WCAG 1.4.1), static accessible labels with `aria-busy` async guards (preventing `"unavailable"` chatter), `aria-valuetext` sliders, and `Escape` / focus-trap / `inert` modal isolation.
- **Reusable Primitives (`apps/web/src/app/primitives/`):** `StatusBadgeComponent`, `SegmentedControlComponent`, `ToggleSwitchComponent`, `DrawerComponent`, and `ScrollableRegionDirective` (`[uiScrollableRegion]` — dynamically sets `tabindex="0"`, `role="group"`, and accessible name only while a table actually overflows). Enforced domain-agnostic via ESLint `no-restricted-imports`.

### Infrastructure Validation & Live Smoke Test (from repo root)

```powershell
docker compose -f infra/docker-compose.yml config --quiet
docker compose -f infra/docker-compose.yml -f infra/docker-compose.grafana.yml config --quiet

# Run end-to-end 8-container smoke test (idempotent payment -> async settlement -> HMAC reconciliation)
python scripts/compose-smoke-test.py --use-existing
```

### Pre-Built Container Images (`ghcr.io`) & Supply-Chain Security

Every push to `main` and every `release-please` SemVer release builds all five service Dockerfiles in parallel, enforces a pre-push **Trivy** vulnerability gate (`CRITICAL`/`HIGH` with fixes) with SARIF uploaded to GitHub Code Scanning, publishes immutable images (`latest`, `sha-<commit>`, and `vX.Y.Z`) with **SPDX SBOMs** to GitHub Container Registry, and signs **SLSA build provenance attestations**:

- `ghcr.io/jjbenak90/scholar-pay-billing-api`
- `ghcr.io/jjbenak90/scholar-pay-reconciliation-api`
- `ghcr.io/jjbenak90/scholar-pay-gateway-mock`
- `ghcr.io/jjbenak90/scholar-pay-payments-worker`
- `ghcr.io/jjbenak90/scholar-pay-web`

```powershell
# Pull a pre-built image and verify its signed SLSA build provenance
docker pull ghcr.io/jjbenak90/scholar-pay-billing-api:latest
gh attestation verify oci://ghcr.io/jjbenak90/scholar-pay-billing-api:latest --owner jjbenak90
```

- **CodeQL SAST:** Scans both `csharp` (manual `.NET 10` build) and `javascript-typescript` with `security-extended` queries on pushes, PRs, and weekly schedules.
- **Immutable Action Pins:** Every external GitHub Action across all five workflows is pinned to a 40-character commit SHA (enforced by `InfrastructureContractTests`) and updated automatically by Dependabot.
- **Automated SemVer Releases:** Conventional Commits drive [`release-please`](.github/workflows/release-please.yml) to maintain [`CHANGELOG.md`](CHANGELOG.md), cut GitHub Releases, and chain SemVer container publishing without requiring Personal Access Tokens.

---

## Repository Structure & Documentation

```text
scholar-pay/
├── src/
│   ├── ScholarPay.slnx                 # .NET 10 solution root
│   ├── ScholarPay.Shared/              # Event contracts, OTel/Serilog setup, PiiRedactor, WebhookSigner, JWT auth
│   ├── ScholarPay.Billing.Api/         # Institutions, plans, enrollments, idempotent payments, outbox, SignalR
│   ├── ScholarPay.Payments.Worker/     # MassTransit consumer, Polly resilient gateway client, DLQ, Autopay
│   ├── ScholarPay.Gateway.Mock/        # Chaos-enabled processor & HMAC-SHA256 settlement webhook sender
│   └── ScholarPay.Reconciliation.Api/  # Webhook verification, ledger, sweep engine, triage & immutable audit
├── tests/
│   ├── ScholarPay.UnitTests/           # xUnit domain, reconciliation, idempotency, HMAC & PII tests
│   ├── ScholarPay.ArchTests/           # NetArchTest microservice isolation & domain boundary rules
│   └── ScholarPay.IntegrationTests/    # Real MongoDB rs0 + RabbitMQ Testcontainers integration tests
├── apps/web/                           # Angular 22 SPA (Signals, OnPush, Tailwind v4, Vitest, Playwright + Axe)
│   ├── src/app/primitives/             # 5 net-new domain-agnostic WCAG 2.2 AA UI primitives
│   ├── src/app/features/               # Family Portal, Admin Plans & Autopay, Chaos & Reconciliation Hub
│   └── e2e/                            # Cross-engine Playwright + WCAG 2.2 AA E2E suites
├── infra/
│   ├── docker-compose.yml              # Full 8-container local stack (with .NET Aspire Dashboard)
│   ├── docker-compose.grafana.yml      # Free Grafana LGTM (Prometheus + Tempo + Loki + Grafana) OTLP override
│   └── grafana/                        # Provisioned dashboard JSON & Unified Alerting rules
├── docs/
│   ├── adr/                            # Architecture Decision Records (0001–0004)
│   └── runbook.md                      # Production incident triage runbook
├── scripts/
│   ├── check-backend-coverage.py       # Cobertura coverage merger & line-coverage floor enforcer
│   └── compose-smoke-test.py           # Cross-platform 8-container end-to-end Docker Compose smoke test
├── CHANGELOG.md                        # Auto-maintained release changelog via release-please
└── .github/
    ├── workflows/                      # SHA-pinned CI, CD Containers (Trivy/GHCR/SLSA), CodeQL, PR Guardrails & Release Please
    ├── dependabot.yml                  # Grouped weekly updates (NuGet, npm, Docker, Compose, GitHub Actions)
    ├── CODEOWNERS                      # Default repository review ownership
    └── PULL_REQUEST_TEMPLATE.md        # Standardized verification, PCI & WCAG 2.2 AA PR checklist
```

### Architecture Decision Records & Runbook

- [`docs/adr/0001-mongodb-and-transactional-outbox.md`](docs/adr/0001-mongodb-and-transactional-outbox.md) — MongoDB replica set & transactional outbox consistency
- [`docs/adr/0002-idempotency-and-payment-resilience.md`](docs/adr/0002-idempotency-and-payment-resilience.md) — Mandatory idempotency keys, Polly resilience & DLQ handling
- [`docs/adr/0003-opentelemetry-and-datadog-readiness.md`](docs/adr/0003-opentelemetry-and-datadog-readiness.md) — Vendor-neutral OpenTelemetry instrumentation & OTLP portability
- [`docs/adr/0004-async-reconciliation-and-chaos-testing.md`](docs/adr/0004-async-reconciliation-and-chaos-testing.md) — Asynchronous reconciliation engine, HMAC webhooks & Chaos Simulator
- [`docs/runbook.md`](docs/runbook.md) — Production incident triage playbooks (503 spikes, DLQ surges, HMAC failures, settlement discrepancies, outbox backlogs)

---

## Next Steps

Concrete production-readiness milestones planned beyond the current portfolio build:

1. **OIDC / OAuth 2.0 Identity & Multi-Tenant Scoping:** Replace `POST /api/auth/demo-token` with a real OpenID Connect provider (e.g., Microsoft Entra ID, Auth0, or Keycloak) using Authorization Code + PKCE, refresh token rotation, and per-institution `tenant_id` claim enforcement across billing and reconciliation queries.
2. **Live Payment Processor Adapter & Webhook Rotation:** Implement a real processor adapter (e.g., Stripe or Braintree) behind `IGatewayClient` alongside `Gateway.Mock`, adding webhook timestamp replay-window validation and zero-downtime dual-secret HMAC rotation.
3. **Production Security Hardening & Secret Management:** Externalize JWT signing keys, HMAC secrets, and database credentials into Azure Key Vault / AWS Secrets Manager, enforce ASP.NET Core per-payer/per-IP rate limiting on payment endpoints, tighten Content-Security-Policy (CSP) headers in Nginx, and persist ASP.NET Core Data Protection keys outside ephemeral container storage.
4. **Automated Load & Resilience Benchmarking:** Add `k6` / `NBomber` load-test suites to benchmark MongoDB transactional outbox drain throughput, concurrent `Idempotency-Key` contention, and Polly circuit-breaker open/half-open/closed recovery times under sustained fault injection.
5. **Cloud Deployment & Infrastructure as Code:** Provision managed MongoDB Atlas, message broker, TLS ingress, and container workloads (Azure Container Apps or Kubernetes) via Terraform/Bicep with automated blue/green or canary CD pipelines.
