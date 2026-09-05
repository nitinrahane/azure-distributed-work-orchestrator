# Architecture

This is the compact diagram set. See the [engineering architecture and design](engineering-design.md) for requirements, invariants, detailed tradeoffs, failure analysis, capacity planning, security boundaries, and the production-readiness assessment.

## System context

```mermaid
C4Context
  title Multi-tenant distributed work orchestration
  Person(caller, "SaaS caller", "Submits work and reads job status")
  System(system, "Work orchestrator", "Schedules and executes connector work fairly")
  System_Ext(connector, "External connector", "Independent tenant quotas and variable reliability")
  System_Ext(ops, "Operations", "Observes, replays, and tunes the platform")
  Rel(caller, system, "Submit/status", "HTTPS/JSON")
  Rel(system, connector, "Rate-limited requests", "HTTPS")
  Rel(ops, system, "Metrics, traces, DLQ replay")
```

## Containers

```mermaid
flowchart TB
  subgraph Edge
    API[Work API]
    EH[(Event stream)]
  end
  subgraph ControlPlane[Scheduling control plane]
    ING[Ingress processor]
    SCHED[Tenant scheduler]
    REDIS[(Redis)]
    DB[(PostgreSQL)]
  end
  subgraph DataPlane[Execution data plane]
    HIGH[[Urgent queue]]
    NORMAL[[Normal queue]]
    WORKER[Execution workers]
    DLQ[[DLQ]]
  end
  API --> EH --> ING --> SCHED
  SCHED <--> REDIS
  SCHED <--> DB
  SCHED --> HIGH & NORMAL
  HIGH & NORMAL --> WORKER
  WORKER --> DB
  WORKER -. fan-out .-> SCHED
  HIGH & NORMAL -. poison/exhausted .-> DLQ
```

## Scheduling sequence

```mermaid
sequenceDiagram
  participant A as API
  participant E as Event Hubs
  participant I as Ingress
  participant P as PostgreSQL
  participant S as Scheduler
  participant R as Redis
  participant B as Service Bus
  participant W as Worker
  A->>P: Insert tenant + idempotency key
  P-->>A: New or existing job ID
  A->>E: Publish only if new
  E->>I: At-least-once event
  I->>P: Upsert deterministic tasks
  I->>B: Enqueue scheduling candidates
  B->>S: Candidate stream
  S->>S: Weighted DRR + urgent burst bound
  S->>R: Atomic quota + concurrency lease
  alt capacity available
    R-->>S: Acquired
    S->>B: Urgent or normal execution queue
    B->>W: Locked delivery
    W->>P: Running -> terminal/retry
    W->>R: Release concurrency lease
    opt bounded child expansion
      W->>P: Upsert child tasks
      W->>B: Schedule children
    end
  else quota exhausted
    R-->>S: Denied
    S->>S: Retain candidate with backoff
  end
```

## State model

```mermaid
stateDiagram-v2
  [*] --> Pending
  Pending --> Blocked: dependency incomplete
  Pending --> Ready: dependencies complete
  Blocked --> Ready
  Ready --> Running: atomic claim
  Running --> Completed
  Running --> RetryScheduled: transient failure
  RetryScheduled --> Running: delay elapsed + atomic claim
  Running --> DeadLettered: permanent/exhausted
  Pending --> Cancelled
  Ready --> Cancelled
  Completed --> [*]
  DeadLettered --> [*]
  Cancelled --> [*]
```

## Scaling and backpressure

The API keeps one warm replica to avoid admission cold starts. Workers scale from zero to 30 based on Service Bus depth. The ingress and scheduler retain one replica because partition ownership and fairness benefit from a stable control plane. Every service still scales horizontally.

Backpressure is applied in layers: API request limits, Event Hubs retention, bounded ingress channels, Service Bus queue depth, broker prefetch, scheduler admission, Redis leases, and connector timeouts. Scaling does not bypass downstream tenant quotas.

## Consistency boundaries

PostgreSQL is authoritative for job/task state. Redis state is reconstructable coordination data. Brokers deliver at least once; consumers therefore assume duplicates. The runnable reference uses deterministic identities, uniqueness constraints, and an atomic execution claim. Inbox/outbox schema is included as the next transaction boundary; a production extension must activate its relay and checkpoint Event Hubs with Blob Storage so database commits and message publication are independently recoverable.
