# ADR 0004: Asynchronous Reconciliation & Chaos Fault Injection

- **Status:** Accepted
- **Date:** 2026-12-23

## Context

Even with Transactional Outbox consistency and idempotent APIs, real-world payment rails diverge: processor webhooks are dropped or delivered twice, fee adjustments cause settlement amount drift, or workers exhaust retries during sustained downstream outages. Financial platforms must detect discrepancies automatically and provide an audited human-in-the-loop resolution workflow.

## Decision

1. **Asynchronous settlement reconciliation in `ScholarPay.Reconciliation.Api`:**
    - Maintain an internal payment ledger updated from RabbitMQ domain events alongside raw gateway settlement webhook documents verified via constant-time HMAC-SHA256 (`X-ScholarPay-Signature` using `CryptographicOperations.FixedTimeEquals`).
    - Run automated and on-demand reconciliation sweeps classifying discrepancies into typed exceptions:
        - `MISSING_SETTLEMENT` — internal ledger marked paid, no gateway settlement received.
        - `DUPLICATE_CHARGE` — gateway settled multiple times for a single payment/installment.
        - `AMOUNT_MISMATCH` — gateway settled amount differs from internal ledger amount (in cents).
        - `ORPHAN_SETTLEMENT` — gateway settled a payment ID unknown to the internal ledger.
        - `DLQ_FAILURE` — payment exhausted retries and landed in the RabbitMQ dead-letter queue.
2. **Audited human-in-the-loop triage:**
    - Operations engineers inspect side-by-side Internal Ledger vs. Gateway Settlement JSON diffs in the Angular **Admin Chaos & Reconciliation Hub** and execute **Replay**, **Resolve with Adjustment**, or **Dismiss as Verified** actions.
    - Every triage action requires a reason code and appends an immutable `AuditEntry` (recording actor, UTC timestamp, `traceId`, action, and reason code) — audit records are never updated or deleted.
3. **Built-in Chaos Simulator (`ScholarPay.Gateway.Mock` + Admin Hub):**
    - Expose live runtime chaos knobs (gateway 503 failure %, artificial latency ms, duplicate webhook injection, dropped settlements, and amount drift in cents) so resilience, reconciliation matching, and observability can be continuously verified in local demos and E2E tests.

## Trade-Offs

- **Pros:** Turns silent payment drift into visible, auditable operational queues; enables repeatable chaos testing of Polly retries, DLQ handling, and reconciliation rules without external sandbox flakiness.
- **Cons:** Chaos endpoints must remain strictly admin-authorized and disabled (or omitted from routing) in production environments.
