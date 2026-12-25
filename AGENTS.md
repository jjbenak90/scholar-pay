# AGENTS.md — scholar-pay

## Stack & Project Layout

- **Backend runtime & tooling**: .NET 10 LTS, ASP.NET Core Web API (`[ApiController]` / `ControllerBase` under `Controllers/`), SignalR, MongoDB (single-node replica set `rs0` for multi-document ACID transactions), RabbitMQ + MassTransit (Transactional Outbox & DLQ), Polly (`Microsoft.Extensions.Http.Resilience`), OpenTelemetry (OTLP traces, metrics, and Serilog trace-correlated structured JSON logs), Roslyn analyzers (`TreatWarningsAsErrors`), xUnit, NetArchTest, and Testcontainers (MongoDB + RabbitMQ).
- **Frontend runtime & tooling**: Angular (latest, standalone components, Signals, `OnPush` change detection, reactive forms, functional HTTP interceptors & route guards), TypeScript (`strict: true`, `isolatedModules: true`), Tailwind CSS v4, ESLint flat config (`typescript-eslint`, `@angular-eslint`, `eslint-plugin-playwright`, `eslint-config-prettier`), Prettier, Vitest, Testing Library (`@testing-library/angular`, `@testing-library/user-event`), and Playwright + `@axe-core/playwright` (`apps/web/e2e/`).
- **Observability, containers & CI/CD**: Docker Compose (`infra/docker-compose.yml`) with local `.NET Aspire Dashboard` (`http://localhost:18888`), Datadog production OTLP override & dashboards (`infra/docker-compose.datadog.yml`, `infra/datadog/`), and GitHub Actions (`ci.yml`, `pr-guardrails.yml`).
- **Directory layout & colocation**:
    - `src/ScholarPay.slnx`: solution root for all `.NET 10` services and test projects.
    - `src/ScholarPay.Shared/`: cross-service event contracts, OpenTelemetry/Serilog observability setup, `PiiRedactor`, constant-time HMAC-SHA256 `WebhookSigner`, and JWT demo auth helpers.
    - `src/ScholarPay.Billing.Api/`: K-12 & Higher-Ed institutions, payment plan templates, student enrollments, installment schedules, tokenized payment methods, `Idempotency-Key` middleware, MongoDB Transactional Outbox publisher, Autopay trigger, and SignalR live updates hub.
    - `src/ScholarPay.Payments.Worker/`: MassTransit consumer for `PaymentRequested`, Polly-resilient gateway HTTP client, DLQ fault handling, and Autopay scheduler.
    - `src/ScholarPay.Gateway.Mock/`: simulated external payment processor reading live Chaos settings (503 rate, artificial latency, duplicate webhooks, dropped settlements, amount drift) and emitting HMAC-signed settlement webhooks.
    - `src/ScholarPay.Reconciliation.Api/`: HMAC-verified webhook ingestion, internal ledger, reconciliation exception engine (`MISSING_SETTLEMENT`, `DUPLICATE_CHARGE`, `AMOUNT_MISMATCH`, `ORPHAN_SETTLEMENT`, `DLQ_FAILURE`), immutable audit log, and Admin Chaos/Triage API.
    - `tests/ScholarPay.UnitTests/`: xUnit tests for domain logic, reconciliation matching, idempotency hashing, HMAC signing, and PII redaction.
    - `tests/ScholarPay.ArchTests/`: NetArchTest rules enforcing microservice isolation and clean domain boundaries.
    - `tests/ScholarPay.IntegrationTests/`: Testcontainers integration tests running against real MongoDB and RabbitMQ.
    - `apps/web/`: Angular SPA (`src/app/core/`, `src/app/shared/`, `src/app/features/family/`, `src/app/features/admin/`) with colocated `*.spec.ts` unit tests (never create a separate `src/test/` directory) and `e2e/` Playwright + `@axe-core/playwright` WCAG 2.2 AA tests.
    - `docs/`: `docs/adr/` (Architecture Decision Records) and `docs/runbook.md` (production incident triage runbook).
    - `.github/workflows/`: `ci.yml` and `pr-guardrails.yml`.

## Architecture Boundaries (Enforced by `ScholarPay.ArchTests`)

- `ScholarPay.Shared` contains **only** cross-service event contracts, observability/telemetry wiring, security/PII utilities, and shared auth helpers. It must never reference service-specific projects.
- Service projects (`Billing.Api`, `Payments.Worker`, `Gateway.Mock`, `Reconciliation.Api`) must **never** directly reference each other's assemblies; inter-service communication happens strictly over RabbitMQ/MassTransit events or documented HTTP contracts.
- Domain/core types must remain decoupled from ASP.NET Core transport concerns (`Microsoft.AspNetCore.*`).

## Payments, Security & Regulated-Environment Invariants

- **No raw payment secrets (PCI-conscious)**: Never accept, store, or log raw PAN (card numbers), CVV, or raw bank account/routing numbers. Only tokenized references (`tok_card_*`, `tok_ach_*`) and masked `last4` digits are permitted.
- **PII redaction**: Never log raw payer emails, names, or payment tokens unmasked. Always route sensitive values through `PiiRedactor` / structured logging enrichers in `ScholarPay.Shared`.
- **Integer cents for all money**: Represent every monetary value in integer cents (`long *Cents` in C#, `number` `*Cents` in TypeScript) and format via a shared currency formatter. Never use `float` or `double` for money.
- **Mandatory idempotency**: Every mutating payment endpoint must require an `Idempotency-Key` header persisted with a unique MongoDB index `(IdempotencyKey, RequestHash)`. Replayed requests with the same key and payload return the original cached response; reusing a key with a different payload returns `409 Conflict`.
- **Transactional Outbox**: Never publish a payment event outside the MongoDB Transactional Outbox boundary when writing payment state.
- **Webhook security**: Every incoming gateway settlement webhook must verify `X-ScholarPay-Signature` (HMAC-SHA256) using constant-time comparison (`CryptographicOperations.FixedTimeEquals`) before processing.
- **Immutable audit log**: Never update or delete `AuditEntry` documents; append new entries recording actor, UTC timestamp, `traceId`, action, and mandatory reason code.
- **Resilience & DLQ**: External HTTP calls (`Payments.Worker` -> `Gateway.Mock`) must use `Microsoft.Extensions.Http.Resilience` (Polly exponential backoff + jitter, timeout, circuit breaker). Exhausted broker failures must route to the RabbitMQ DLQ and surface a `DLQ_FAILURE` reconciliation exception.
- **Observability**: Every backend service must register `AddScholarPayObservability(...)` to emit OTLP distributed traces, custom business metrics, and trace-correlated structured JSON logs.

## Naming Conventions

- **Backend (`.NET` / C#)**:
    - Projects & namespaces: `ScholarPay.<Service>.<Layer>` (`ScholarPay.Billing.Api.Domain`, `ScholarPay.Reconciliation.Api.Services`).
    - Async methods: suffix with `Async` and accept `CancellationToken cancellationToken = default`.
    - Domain events: past-tense immutable records (`PaymentRequested`, `PaymentSucceeded`, `PaymentFailed`, `SettlementReceived`, `ReconciliationExceptionRaised`).
    - Constants: `PascalCase` `const` / `static readonly` grouped in dedicated constants classes.
    - Test methods & factories: descriptive `Method_Scenario_ExpectedBehavior` naming and `Make<Entity>(...)` fixture builders.
- **Frontend (`Angular` / TypeScript)**:
    - Files & folders: Angular kebab-case feature colocation (`chaos-reconciliation-hub.component.ts`, `.html`, `.spec.ts`; `payment-api.service.ts`; `cents.pipe.ts`, `cents.pipe.spec.ts`).
    - Symbols & exports: prefer named exports; output events use semantic names (`paymentSubmitted`, `exceptionResolved`); internal handlers use `handle<Action>` (`handleDuplicateClickTest`, `handleResolveException`).
    - Constants & configuration maps: `SCREAMING_SNAKE_CASE` (`EXCEPTION_BADGE_CONFIG`, `DEFAULT_CHAOS_CONFIG`, `IDEMPOTENCY_HEADER`) with `as const` or `Record<UnionType, ...>`.
    - Test factories: `make<Entity>(overrides)` (`makeEnrollment`, `makeInstallment`, `makeReconciliationException`).
    - Domain IDs & fallback test selectors: prefixed domain IDs (`INST-*`, `PLAN-*`, `ENR-*`, `PAY-*`, `EXC-*`) and kebab-case `data-testid` values only when accessible role/label queries are insufficient.

## Formatting, Styling & Code Conventions

- **Formatting (`.editorconfig` & `.prettierrc`)**: tabs (`indent_style = tab`, `tab_width = 4`, `useTabs: true`) for C#, TypeScript, HTML, CSS, and JSON; 2 spaces for YAML (`.yml`, `.yaml`). In TypeScript, use single quotes, semicolons, ES5 trailing commas, and automatic Tailwind class sorting.
- **Tailwind CSS v4 only**: avoid inline `style` bindings in Angular templates for static or themeable styling.
- **No magic numbers**: extract fee percentages, retry counts, timeouts, chaos thresholds, pagination defaults, and test fixture values into named constants (`SCREAMING_SNAKE_CASE` `as const` in TS; `const` / `static readonly` in C#).
- **No nested ternaries**: use flat early-return helper functions, C# `switch` expressions, or typed `Record<...>` config maps.
- **TypeScript & Angular discipline**:
    - Use `import type` (or inline `type` specifiers) for type-only imports (`isolatedModules: true`).
    - Use standalone components, Angular Signals (`signal`, `computed`, `input`, `output`), `ChangeDetectionStrategy.OnPush`, and typed reactive forms.
    - Keep HTTP calls inside typed services under `apps/web/src/app/core/services/`; never inject `HttpClient` directly into presentational components.
    - Keep utility functions pure and non-mutating (`[...items].sort(...)`).
- **C# & .NET discipline**:
    - Enable `<Nullable>enable</Nullable>` and `<TreatWarningsAsErrors>true</TreatWarningsAsErrors>` via `Directory.Build.props`.
    - Propagate `CancellationToken` through every async boundary, use `System.Text.Json`, and structure HTTP APIs using standard ASP.NET Core Web API controllers (`[ApiController]`, `ControllerBase`, `[Route]`, typed `ActionResult<T>`, `[ProducesResponseType]`) kept thin by delegating domain rules to testable services.

## Testing & Accessibility Invariants

- **Backend testing**:
    - Every new domain rule, security check, or bug fix requires a unit test in `tests/ScholarPay.UnitTests/`.
    - Prefer xUnit `[Theory]` (`[InlineData]` / `[MemberData]`) over single-case `[Fact]` tests: every newly created test should execute against an exhaustive dataset covering the happy path, non-happy path, and edge cases (reserve `[Fact]` strictly for truly parameterless single-invariant or full-lifecycle scenarios).
    - Architectural boundary rules live in `tests/ScholarPay.ArchTests/` and must stay green.
    - Persistence, idempotency index, transactional outbox, and broker contracts are verified with real MongoDB/RabbitMQ containers in `tests/ScholarPay.IntegrationTests/`.
- **Frontend testing (Vitest, Testing Library & Playwright)**:
    - Colocate unit tests alongside source files (`*.spec.ts`).
    - Simulate interactions with `@testing-library/user-event` (`userEvent.setup()`) rather than `fireEvent`.
    - Prefer accessible queries in priority order: **`findByRole` / `getByRole`** first, then `ByLabelText` / `ByText`, over `data-testid`; reserve `queryBy*` for asserting absence.
    - Run real-browser Playwright + `@axe-core/playwright` WCAG 2.2 AA audits in `apps/web/e2e/` covering Family payments (including duplicate-click idempotency), Chaos injection, and Admin Reconciliation triage.
- **WCAG 2.2 AA & screen-reader hygiene (Windows Narrator & NVDA)**:
    - Render a `sr-only focus:not-sr-only focus:fixed` skip link (`Skip to main content`) and proper landmarks (`banner`, `navigation`, `main`, named `region`s, and `complementary` for the Reconciliation Diff Drawer).
    - Ensure full keyboard operability and visible high-contrast focus rings across all forms, role switchers, Chaos Simulator sliders/toggles, exception tables, and drawers/modals (including `Escape` to close and focus restoration to the triggering control).
    - Keep `aria-label` values stable on focused controls; expose dynamic slider values via `aria-valuetext`.
    - Announce SignalR payment transitions and reconciliation actions cleanly via polite `role="status"` live regions and route validation/gateway failures to assertive `role="alert"` regions without duplicating `aria-live` attributes.
    - **Non-color visual cues (WCAG 1.4.1)**: never rely on color alone for payment states (`Pending`, `Processing`, `Settled`, `Failed`) or exception severities — always pair color with explicit text labels and distinct icons/badges.

## Agent Workflow & Commit Delivery

- **Strict Atomic Commits (Non-Negotiable)**:
    - Every commit MUST be small, focused, single-purpose (one logical unit of work), and **independently green against every CI gate**.
    - **Never defer tests to a later commit**: every feature commit MUST include the unit and/or integration tests needed to cover the code it adds or modifies so CI never turns red on `main` (including the backend `>= 38%` unit and `>= 80%` merged Coverlet floors, NetArchTest gates, and frontend Vitest coverage/ESLint/Playwright gates).
    - **Never** create large, unfocused commits or dump multiple subsystems/features into the working tree at once.
    - Verify the build, formatter, linter, tests, and applicable CI coverage thresholds pass cleanly for every commit before moving on.
- **Manual test plan on every commit**: Always provide a comprehensive manual test plan alongside every change set / commit covering affected API/worker/UI flows, keyboard navigation, screen-reader (Narrator/NVDA) behavior, observability/logs, and browser console checks as applicable.
- **Conventional Commit message with body on every commit**: Always provide a ready-to-use, plain-text Conventional Commit message (`type(scope): concise summary`) that **always includes a multi-paragraph or bulleted body** (never a header-only commit message, and without PowerShell/shell `git` commands) for every commit.

## Windows PowerShell 5.1 & Verification Commands

- PowerShell 5.1 does not support `&&` as a command separator; chain commands with `;` or check `$LASTEXITCODE`.
- **Backend verification** (from repo root):
    - `dotnet build src/ScholarPay.slnx -c Release --warnaserror`
    - `dotnet test tests/ScholarPay.UnitTests/ScholarPay.UnitTests.csproj -c Release --no-build; dotnet test tests/ScholarPay.ArchTests/ScholarPay.ArchTests.csproj -c Release --no-build`
    - `dotnet test tests/ScholarPay.IntegrationTests/ScholarPay.IntegrationTests.csproj -c Release` (requires Docker Desktop running)
- **Frontend verification** (from `apps/web/`):
    - `npm run format; npm run check` (runs `format:check`, `lint`, `typecheck`, and unit tests)
    - `npm run build`
    - `npm run test:e2e` (real-browser Playwright + `@axe-core/playwright` WCAG 2.2 AA suite)
- **Infrastructure verification** (from repo root):
    - `docker compose -f infra/docker-compose.yml config --quiet`
