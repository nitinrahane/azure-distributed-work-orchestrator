# Operations runbook

## Service-level signals

| Signal | Meaning | First response |
|---|---|---|
| Event Hubs consumer lag rising | Ingress cannot normalize at arrival rate | Check ingress replicas, partition ownership, and PostgreSQL latency |
| Schedule queue depth rising | Fairness/rate gates or scheduler capacity are limiting | Check Redis latency, quota-denied counters, scheduler CPU |
| Urgent age rising | Urgent SLO at risk | Check urgent queue depth, worker replicas, connector latency |
| Normal age rising while urgent is busy | Starvation protection may be mis-tuned | Inspect urgent burst ratio and reserved normal dispatch |
| Retry count rising | External connector instability | Group by connector and response class; open circuit if needed |
| DLQ count non-zero | Permanent, poison, or exhausted messages | Quarantine, diagnose, repair, then replay deliberately |
| Redis lease count stays high | Worker crash or excessive lease duration | Compare active workers; allow TTL recovery before intervention |

## DLQ replay

1. Pause automatic replay and capture the message ID, tenant, connector, delivery count, and failure classification.
2. Confirm the cause is fixed and the target operation is idempotent.
3. Replay into the schedule queue, not directly into an execution queue, so fairness and quotas are reapplied.
4. Preserve the original message ID and trace link; add a replay audit identifier.
5. Monitor completion and stop if the same classification recurs.

## Redis degradation

The scheduler fails closed when it cannot acquire quota state. Jobs remain durable in PostgreSQL and Service Bus. Restore Redis, allow expired leases to settle, then resume dispatch. Do not bypass quota enforcement to clear backlog.

## PostgreSQL degradation

Reduce ingress/scheduler concurrency, rely on Event Hubs retention and Service Bus durability, and preserve backpressure. After recovery, verify inbox/outbox consistency and compare terminal job counts with broker depth.

## Tuning sequence

1. Measure connector latency and quota headroom.
2. Tune per-tenant token windows and concurrency before increasing worker replicas.
3. Tune queue prefetch and handler concurrency.
4. Tune KEDA thresholds and replica bounds.
5. Re-run fairness and priority load tests after every policy change.
