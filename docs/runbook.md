# ScholarPay Production Incident Triage Runbook

Operational guide for diagnosing and resolving payment pipeline, gateway, webhook, and reconciliation incidents in **ScholarPay**.

---

## 1. Quick Reference

| Component | Local URL / Port | Health / UI Check |
| :--- | :--- | :--- |
| Angular SPA (Family + Admin) | `http://localhost:4200` | Web UI |
| `ScholarPay.Billing.Api` | `http://localhost:5001` | `GET /health` |
| `ScholarPay.Reconciliation.Api` | `http://localhost:5002` | `GET /health` |
| `ScholarPay.Gateway.Mock` | `http://localhost:5003` | `GET /health` |
| .NET Aspire Dashboard (OTLP UI) | `http://localhost:18888` | Traces, Metrics, Structured Logs |
| RabbitMQ Management UI | `http://localhost:15672` | Queues & `*_error` DLQs (`guest` / `guest`) |

> **Security Reminder:** Never paste raw payer PII, JWTs, or HMAC secrets into incident tickets or chat logs. Reference only `paymentId`, `exceptionId`, `institutionId`, and `traceId`.

---

## 2. Playbook: Gateway 503 Spike or Circuit Breaker Open

**Symptoms:**
- Rise in `scholarpay.payments.failed` counter or `scholarpay.gateway.duration.ms` p95 latency in Aspire Dashboard / Datadog.
- Structured logs from `ScholarPay.Payments.Worker` show Polly retry attempts followed by `BrokenCircuitException` or HTTP `503`.

**Triage Steps:**
1. Verify `ScholarPay.Gateway.Mock` health (`GET /health`) and check live Chaos Simulator settings in the **Admin → Chaos & Reconciliation Hub** (confirm `GatewayFailureRatePercent` and `GatewayLatencyMs` were not left elevated in non-prod).
2. Inspect failing traces in Aspire Dashboard (`http://localhost:18888`) filtered by `service.name = ScholarPay.Payments.Worker` and `status = Error`.
3. Confirm Polly circuit breaker transitions (`Half-Open` → `Closed`) once gateway availability recovers.
4. For payments that exhausted retries during the outage, follow **Playbook 3 (DLQ Surge)** to replay safely using the original `Idempotency-Key`.

---

## 3. Playbook: RabbitMQ Dead-Letter Queue (`DLQ_FAILURE`) Surge

**Symptoms:**
- Increasing message depth in RabbitMQ `*_error` queues (`http://localhost:15672`).
- New `DLQ_FAILURE` exceptions appearing in **Admin → Chaos & Reconciliation Hub**.

**Triage Steps:**
1. Identify the root cause before replaying (gateway outage, malformed contract, MongoDB connectivity). Never blindly replay while the downstream fault is still active.
2. Open a `DLQ_FAILURE` exception in the **Reconciliation Diff Drawer**, copy its `traceId`, and inspect the full span waterfall and exception stack trace in Aspire Dashboard / Datadog.
3. Once the underlying fault is mitigated, use the Admin Hub **Replay** action (providing a mandatory reason code such as `GATEWAY_OUTAGE_RECOVERY`) so the replay is recorded in the immutable audit log and carries idempotent metadata (`IsReplay = true`).
4. Confirm the payment transitions to `Settled` via SignalR/ledger and the exception status updates to `Resolved`.

---

## 4. Playbook: Webhook Signature Verification Failures (`401 Unauthorized`)

**Symptoms:**
- `ScholarPay.Reconciliation.Api` logs rejected settlement webhooks due to missing or invalid `X-ScholarPay-Signature` headers.
- Increasing `MISSING_SETTLEMENT` exceptions even though the gateway authorized payments.

**Triage Steps:**
1. Confirm `Webhook:Secret` matches between `ScholarPay.Gateway.Mock` (sender) and `ScholarPay.Reconciliation.Api` (receiver).
2. Check whether a reverse proxy or middleware modified the raw request body (whitespace/encoding changes invalidate the HMAC-SHA256 digest).
3. Never disable constant-time signature validation (`WebhookSigner.VerifySignature`) as a workaround. Rotate/align the shared secret, restart affected services, and trigger a reconciliation sweep.

---

## 5. Playbook: Settlement Discrepancies (`MISSING_SETTLEMENT`, `DUPLICATE_CHARGE`, `AMOUNT_MISMATCH`, `ORPHAN_SETTLEMENT`)

**Triage Steps:**
1. Open **Admin → Chaos & Reconciliation Hub** and run an on-demand **Reconciliation Sweep** to ensure the exception queue reflects the latest settlements.
2. Select an exception to inspect the side-by-side **Internal Ledger vs. Gateway Settlement JSON Diff**:
    - **`MISSING_SETTLEMENT`:** Confirm whether the settlement webhook was delayed or dropped. Verify gateway transaction state, then trigger **Replay** or wait for settlement batch completion.
    - **`DUPLICATE_CHARGE`:** Confirm duplicate webhook delivery vs. true duplicate processor settlement. If verified as a duplicate charge, issue processor refund out-of-band and resolve with an adjustment reason code (`DUPLICATE_REFUND_ISSUED`).
    - **`AMOUNT_MISMATCH`:** Compare `AmountCents` vs. `SettledAmountCents` (e.g., processor fee or drift). Resolve with an adjustment entry and mandatory reason code (`PROCESSOR_FEE_ADJUSTMENT` or `AMOUNT_DRIFT_CORRECTED`).
    - **`ORPHAN_SETTLEMENT`:** Verify whether the settlement belongs to an external/unmapped payment or test transaction before dismissing as verified with a reason code.
3. Confirm an immutable `AuditEntry` was appended with your actor identity, UTC timestamp, `traceId`, and reason code.

---

## 6. Playbook: MongoDB Transactional Outbox Backlog

**Symptoms:**
- Payments remain stuck in `Pending` in the Family Portal (`ScholarPay.Billing.Api`), while `Payments.Worker` receives no `PaymentRequested` events.

**Triage Steps:**
1. Verify MongoDB replica set `rs0` health (`rs.status()`) and RabbitMQ broker connectivity.
2. Inspect `ScholarPay.Billing.Api` logs for `OutboxPublisherService` exceptions or MassTransit publish timeouts.
3. Confirm unpublished outbox documents drain automatically once RabbitMQ connectivity returns (do not manually delete outbox rows).

---

## 7. Post-Incident Audit Checklist

- [ ] Root cause documented with `traceId` links (zero raw PII or secrets included).
- [ ] All affected `DLQ_FAILURE` and settlement exceptions triaged with mandatory reason codes.
- [ ] Immutable audit trail verified in `ScholarPay.Reconciliation.Api` (no missing actor/timestamp/reason fields).
- [ ] Regression test added (`ScholarPay.UnitTests`, `ScholarPay.IntegrationTests`, or `apps/web/e2e/`) if the incident revealed a new failure mode.
