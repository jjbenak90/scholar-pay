# ADR 0003: Vendor-Neutral OpenTelemetry & Datadog Readiness

- **Status:** Accepted
- **Date:** 2026-12-23

## Context

Operating distributed payment microservices in production requires end-to-end request visibility across HTTP APIs, asynchronous RabbitMQ consumers, external gateway HTTP calls, and MongoDB operations — without locking instrumentation into a single APM vendor or leaking payer PII into centralized logs.

## Decision

1. **Instrument every backend service once via `AddScholarPayObservability(...)` in `ScholarPay.Shared`:**
    - Emit W3C distributed traces (`traceId` / `spanId`) across ASP.NET Core, `HttpClient`, MassTransit, and custom payment/reconciliation spans.
    - Export custom business metrics: `scholarpay.payments.attempted`, `scholarpay.payments.succeeded`, `scholarpay.payments.failed`, `scholarpay.reconciliation.exceptions`, and `scholarpay.gateway.duration.ms`.
    - Emit structured JSON logs via Serilog correlated with active `traceId` and `spanId` over OTLP.
2. **Local developer telemetry via standalone .NET Aspire Dashboard:**
    - Run the Aspire Dashboard container in `infra/docker-compose.yml` (`http://localhost:18888`) as the local OTLP receiver so engineers get trace waterfalls, metric charts, and structured log search with zero paid accounts.
3. **Zero-code-change Datadog production path:**
    - Provide `infra/docker-compose.datadog.yml` (Datadog Agent with OTLP ingest enabled) plus version-controlled `infra/datadog/dashboard.json` and `infra/datadog/monitors.json`.
    - Switching from local Aspire to Datadog requires only changing `OTEL_EXPORTER_OTLP_ENDPOINT`.
4. **PII-safe logging:**
    - Never log raw payer emails, full names, or payment tokens; pass sensitive fields through `PiiRedactor` before logging.

## Trade-Offs

- **Pros:** Zero vendor lock-in; identical instrumentation locally, in CI, and in production Datadog; fast incident correlation from Angular Reconciliation Hub `traceId` straight to trace waterfalls.
- **Cons:** Requires maintaining consistent OpenTelemetry attribute names (`service.name`, `institution.id`, `payment.id`) across all four services.
