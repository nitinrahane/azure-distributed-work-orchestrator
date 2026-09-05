# ADR 0001: Separate streaming ingress from work delivery

Status: Accepted

## Decision

Use Event Hubs for high-volume ingress and Service Bus Premium for stateful work delivery.

## Rationale

Ingress is an ordered append stream whose consumers may need independent replay, partition scaling, and lag measurement. Event Hubs fits that shape. Execution is command delivery: each task needs a lock, completion or abandonment, delivery counts, scheduled retries, and a dead-letter path. Service Bus fits that shape.

Using one product for both would simplify the service list but weaken one side. Event Hubs does not provide per-message lock settlement or a native DLQ. Service Bus is not intended to be a replayable telemetry/event log at sustained streaming scale.

## Consequences

The ingress processor is an explicit translation boundary. Trace context, message identity, schema version, and tenant identity must survive the translation. Operations must monitor both partition lag and queue depth.
