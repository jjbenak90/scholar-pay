# ADR 0002: Idempotency, PCI Tokenization & Payment Resilience

- **Status:** Accepted
- **Date:** 2026-12-23

## Context

Tuition payments are high-value, regulated financial transactions. Browser double-clicks, flaky mobile connections, or upstream load-balancer retries can submit the same payment request multiple times. External payment processors also suffer transient `503 Service Unavailable` outages and latency spikes. Meanwhile, storing or logging raw card numbers (PAN) or bank account details expands PCI-DSS compliance scope unnecessarily.

## Decision

1. **Mandatory `Idempotency-Key` header on all mutating payment endpoints:**
    - Angular attaches a per-attempt UUID via a functional HTTP interceptor/form token.
    - `ScholarPay.Billing.Api` persists `(IdempotencyKey, RequestHash)` in MongoDB backed by a unique index.
    - Replaying the same key with an identical payload hash returns the original cached response without charging again; reusing the same key with a different payload hash returns `409 Conflict`.
2. **PCI-conscious tokenization only:**
    - Services never accept, store, or log raw PAN, CVV, or bank account/routing numbers.
    - Only pre-tokenized references (`tok_card_*`, `tok_ach_*`) and masked `last4` digits are accepted, validated by `PiiRedactor`.
3. **Polly resilience (`Microsoft.Extensions.Http.Resilience`):**
    - `ScholarPay.Payments.Worker` wraps all HTTP calls to `ScholarPay.Gateway.Mock` with exponential backoff + jitter retries, per-attempt timeouts, and a circuit breaker.
4. **MassTransit retries & Dead-Letter Queue (DLQ):**
    - Transient broker/consumer failures retry with backoff before routing to the RabbitMQ error queue (`*_error`) and publishing a `PaymentFailed` / `DLQ_FAILURE` signal for operations triage and audited replay.

## Trade-Offs

- **Pros:** Zero duplicate charges on client retries or double-clicks; graceful recovery during gateway brownouts; minimal PCI surface area; clear operational recovery path for exhausted failures.
- **Cons:** Adds an extra indexed lookup/write on payment submission and requires thoughtful TTL retention policies on idempotency records in production (e.g., 7 days).
