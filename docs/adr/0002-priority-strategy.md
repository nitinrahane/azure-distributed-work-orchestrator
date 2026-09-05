# ADR 0002: Two queues with bounded urgent preference

Status: Accepted

## Decision

Dispatch execution work to separate `work-urgent` and `work-normal` queues. The scheduler permits at most four consecutive urgent selections while normal work exists.

## Rationale

A single broker priority queue makes starvation behavior dependent on backlog and broker implementation. Separate queues expose backlog, scaling, cost, and SLOs independently. A bounded urgent burst gives time-sensitive work a predictable advantage while reserving progress for normal tasks.

## Consequences

Queue count and operational dashboards increase. The burst bound becomes a policy that must be load-tested. If strict deadline scheduling is later required, the scheduler can add deadline-aware selection without changing worker contracts.
