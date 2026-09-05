# ADR 0004: Design every boundary for at-least-once delivery

Status: Accepted

## Decision

Use tenant-scoped request idempotency keys, deterministic task IDs, database uniqueness constraints, and an atomic execution claim. Retry only classified transient failures with exponential backoff and jitter; dead-letter permanent or exhausted work. Activate inbox receipts and a transactional outbox relay before production rollout.

## Rationale

Exactly-once delivery across a database, stream, queue, and external API is not a useful platform guarantee. Durable brokers redeliver after lost acknowledgements, timeouts, and failover. Idempotent effects make those redeliveries safe.

## Consequences

Connector adapters must define stable operation keys and classify failures. DLQ replay is an audited operational action, not an automatic loop. The runnable reference includes inbox/outbox schema but not the relay; activating it adds operational components and retention policies while closing the database-to-broker crash window.
