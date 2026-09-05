# ADR 0003: Weighted DRR plus distributed token buckets

Status: Accepted

## Decision

Use weighted deficit round-robin for cross-tenant selection. Gate dispatch with atomic Redis token buckets and concurrency leases keyed by tenant and connector.

## Rationale

Rate limiting and fairness solve different problems. A token bucket protects a connector quota but does not stop a high-volume tenant from occupying every scheduling opportunity. DRR gives each active tenant service proportional to its configured weight without scanning its full backlog.

Redis is coordination state, not the source of truth. Atomic scripts keep multiple scheduler replicas consistent. Expiring concurrency leases recover capacity after a crashed worker.

## Consequences

Clock skew, lease duration, and Redis availability affect admission. Conservative defaults fail closed when coordination is unavailable. High-cardinality tenant metrics are aggregated or sampled to control telemetry cost.
