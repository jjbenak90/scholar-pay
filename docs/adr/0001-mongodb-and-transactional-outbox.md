# ADR 0001: MongoDB Document Store & Transactional Outbox

- **Status:** Accepted
- **Date:** 2026-12-23

## Context

ScholarPay serves both K-12 schools and higher-education institutions, each with distinct tuition fee schedules, installment plan templates, raw external payment processor webhook payloads, and append-only reconciliation audit timelines. At the same time, initiating a payment must persist payment state in the database and publish a `PaymentRequested` event to RabbitMQ without risking a dual-write inconsistency (where the database commit succeeds and the broker publish fails, or vice versa).

## Decision

1. **Use MongoDB as the primary document store** for multi-tenant institution plan templates, student enrollments, installment schedules, payment attempts, raw gateway settlement webhook documents, reconciliation exceptions, and immutable audit entries.
2. **Run MongoDB as a single-node replica set (`rs0`)** in local Docker Compose and CI (`Testcontainers.MongoDb`) so multi-document ACID transactions are available everywhere.
3. **Implement the Transactional Outbox pattern in `ScholarPay.Billing.Api`:** Payment documents, `Idempotency-Key` records, and `OutboxMessage` documents are committed atomically inside a single MongoDB transaction. A dedicated background publisher polls unpublished outbox records and dispatches them to RabbitMQ via MassTransit.
4. **Represent all monetary amounts as integer cents (`long *Cents`)** across MongoDB documents, .NET services, and Angular views to eliminate floating-point rounding drift.

## Trade-Offs

- **Pros:** Natural document modeling for heterogeneous school fee schedules and raw processor webhooks; atomic state + event persistence without distributed two-phase commit (2PC).
- **Cons:** At-least-once delivery from the outbox requires strictly idempotent consumers downstream; local and CI containers must initialize the `rs0` replica set on startup.
- **Alternative Considered:** Relational PostgreSQL with `jsonb`. A strong choice for strict relational double-entry accounting (and straightforward to add later as a polyglot ledger), whereas MongoDB directly exercises document modeling, compound unique indexing, and transactional outbox reliability.
