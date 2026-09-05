# Engineering Architecture and Design

| Field | Value |
|---|---|
| System | Azure Distributed Work Orchestrator |
| Status | Accepted reference design |
| Updated | 2026-09-05 |
| Runtime | .NET 10 on Azure Container Apps |
| Infrastructure | Terraform through Azure Developer CLI |
| Audience | Architects, senior engineers, SRE, security, and technical reviewers |

## 1. Executive summary

The platform accepts work for many independent SaaS tenants and executes it against external connectors whose quotas and reliability differ by tenant. The design separates high-volume admission from stateful work delivery, keeps scheduling policy outside the broker, and treats every asynchronous boundary as at-least-once.

The key architectural choice is a tenant-aware control plane combining weighted deficit round-robin fairness, bounded urgent preference, distributed token buckets, and concurrency leases. PostgreSQL is authoritative for jobs and tasks; Redis contains reconstructable coordination state. Worker scaling therefore cannot bypass tenant quotas, and a noisy tenant cannot monopolize shared capacity.

The repository is a runnable reference slice. It implements the critical scheduling, rate-control, idempotent execution, retry, fan-out, and observability paths. The production target adds Azure-managed messaging, identity, secrets, state, and autoscaling through Terraform. Section 18 identifies environment-specific hardening still required before production use.

## 2. Scope

### In scope

- Tenant-scoped job admission and idempotency.
- High-throughput event ingress and durable prioritized work delivery.
- Fair scheduling across tenants with different weights and quotas.
- Global and tenant/connector concurrency protection.
- Bounded recursive fan-out and task dependencies.
- Retry classification, delayed retry, poison isolation, and DLQ operations.
- Horizontal scaling, backpressure, telemetry, security, and deployment guidance.
- A fully local path using protocol-appropriate open-source services.

### Non-goals

- A business-specific workflow or connector contract.
- Arbitrary user-authored workflow definitions.
- Strict global ordering across tenants.
- Distributed exactly-once delivery.
- Multi-region active/active ownership in the initial topology.
- A production UI.

## 3. Architecture drivers

These are reference targets for load testing, not claims about a deployed environment.

| Quality attribute | Reference target | Architectural response |
|---|---|---|
| Availability | 99.9% monthly control-plane target | Stateless services, durable brokers, health probes |
| Admission latency | p95 under 250 ms before broker acknowledgement | Thin API, asynchronous execution, indexed idempotency |
| Urgent dispatch | p95 under 5 s when quota is available | Separate urgent queue, bounded urgent burst |
| Fairness | No active normal tenant starves | Weighted deficit round-robin outside broker order |
| Quota safety | Do not intentionally exceed tenant/connector limits | Atomic Redis gate before dispatch |
| Recovery | Redelivery does not repeat a completed internal task | Stable IDs, constraints, atomic execution claim |
| Backpressure | Memory remains bounded during overload | Bounded channel, broker retention, prefetch and leases |
| Operability | Trace a job from admission to terminal state | Correlated logs, traces, RED and scheduler metrics |
| Cost | Idle execution capacity can scale to zero | Container Apps consumption and KEDA |
| Security | No static Azure service credentials in apps | Managed identity, RBAC, Key Vault references |

## 4. Architectural invariants

1. PostgreSQL is the source of truth for job and task state.
2. Redis loss may reduce availability, but must not lose accepted work.
3. Brokers deliver at least once; all consumers must tolerate duplicates.
4. A worker may dispatch only after both quota and concurrency capacity are acquired.
5. Urgent work receives preference but cannot permanently starve runnable normal work.
6. Recursive expansion is bounded by depth and child-count policies.
7. Scaling workers cannot raise a downstream tenant quota.
8. A terminal task cannot be returned to `Running` by a stale delivery.
9. Operational replay is explicit and observable.
10. No payload body or credential is required in logs or metric labels.

## 5. System context

```mermaid
flowchart LR
    Caller["SaaS caller"]
    Operator["Platform operator"]
    System["Distributed Work Orchestrator"]
    Connector["External connector APIs"]
    Monitor["Azure Monitor / Application Insights"]
    Caller -->|"Submit job / read status"| System
    System -->|"Quota-safe requests"| Connector
    Operator -->|"Observe, tune, replay"| System
    System -->|"Logs, metrics, traces"| Monitor
```

Trust is tenant-scoped at admission and connector-scoped at execution. The system never assumes an external connector is reliable, idempotent, or equally provisioned for each tenant.

## 6. Logical architecture

```mermaid
flowchart TB
    subgraph Admission["Admission plane"]
        API["Work API"]
        EH[("Event Hubs")]
        ING["Ingress processor"]
    end
    subgraph Control["Scheduling control plane"]
        SQ[["Schedule queue"]]
        SCH["Tenant-aware scheduler"]
        REDIS[("Redis\nquota + leases")]
        PG[("PostgreSQL\njob + task state")]
    end
    subgraph Execution["Execution data plane"]
        UQ[["Urgent queue"]]
        NQ[["Normal queue"]]
        WORK["Execution workers"]
        DLQ[["Dead-letter queues"]]
        EXT["External connectors"]
    end
    API --> EH --> ING --> SQ --> SCH
    SCH <--> REDIS
    SCH <--> PG
    SCH --> UQ & NQ
    UQ & NQ --> WORK --> EXT
    WORK --> PG
    WORK -. "bounded children" .-> SQ
    UQ & NQ -. "permanent / exhausted" .-> DLQ
```

| Component | Owns | Must not own |
|---|---|---|
| Work API | Validation, idempotency, admission response, status | Connector execution |
| Event Hubs | Durable ingress, partitions, replay window | Lock settlement or task priority |
| Ingress processor | Normalization, deterministic root tasks, translation | Cross-tenant fairness |
| Schedule queue | Durable candidate delivery | Scheduling policy |
| Tenant scheduler | Fair selection, priority and quota acquisition | Connector business logic |
| Redis | Atomic token and lease coordination | Authoritative history |
| PostgreSQL | Job/task truth, transitions, idempotency | High-frequency distributed counters |
| Execution worker | Atomic claim, connector call, retry and children | Tenant selection policy |
| Service Bus | Locks, settlement, delivery counts, DLQ | Cross-queue fairness |

## 7. Azure deployment topology

```mermaid
flowchart TB
    Internet(("Internet"))
    subgraph RG["Azure resource group"]
        subgraph ACA["Container Apps environment"]
            API["API\nmin 1"]
            ING["Ingress\nmin 1"]
            SCH["Scheduler\nmin 1"]
            WORK["Workers\n0..30"]
        end
        EH[("Event Hubs Standard")]
        SB[("Service Bus Premium")]
        PG[("PostgreSQL Flexible Server")]
        MR[("Azure Managed Redis")]
        KV["Key Vault"]
        ACR["Container Registry"]
        AI["Application Insights"]
        LAW["Log Analytics"]
        ID["User-assigned identity\nper service"]
    end
    Internet -->|HTTPS| API
    API --> EH --> ING --> SB --> SCH --> SB --> WORK
    API & ING & SCH & WORK --> PG
    SCH & WORK --> MR
    WORK -->|HTTPS| Internet
    API & ING & SCH & WORK --> AI --> LAW
    KV -. "secret references" .-> API & ING & SCH & WORK
    ID -. "RBAC" .-> EH & SB & KV & ACR
    ACR -. "managed image pull" .-> ACA
```

The Terraform uses public endpoints for a low-friction reference deployment. A production landing zone should add private endpoints, delegated subnets, private DNS, controlled egress, zone redundancy where supported, and organizational policy assignments.

## 8. Local development topology

```mermaid
flowchart LR
    API[".NET API"] --> RP[("Redpanda")]
    RP --> ING[".NET ingress"]
    ING --> RMQ[("RabbitMQ quorum queues")]
    RMQ --> SCH[".NET scheduler"] --> RMQ --> WORK[".NET worker"]
    API & ING & SCH & WORK --> PG[("PostgreSQL 18")]
    SCH & WORK --> R[("Redis 8")]
    API & ING & SCH & WORK --> OT["OTel Collector"]
    OT --> J["Jaeger"]
    OT --> P["Prometheus"] --> G["Grafana"]
```

Redpanda preserves the Kafka-compatible ingress shape. RabbitMQ provides acknowledgements, quorum queues, and dead-letter routing analogous to the required Service Bus delivery semantics; it is not presented as a byte-for-byte Azure emulator.

## 9. End-to-end processing

```mermaid
sequenceDiagram
    autonumber
    actor C as Caller
    participant A as Work API
    participant P as PostgreSQL
    participant E as Event Hubs
    participant I as Ingress
    participant Q as Service Bus
    participant S as Scheduler
    participant R as Redis
    participant W as Worker
    participant X as Connector
    C->>A: POST /jobs + tenant idempotency key
    A->>P: Insert job if key is new
    P-->>A: Stable job ID + duplicate flag
    opt New admission
        A->>E: Publish SubmitJob
    end
    A-->>C: 202 new / 200 duplicate
    E-->>I: At-least-once event
    I->>P: Upsert deterministic root tasks
    I->>Q: Enqueue candidates
    Q-->>S: Locked candidate
    S->>S: Priority gate + weighted DRR
    S->>R: Atomic tokens + concurrency lease
    alt Capacity granted
        S->>Q: Send urgent or normal work
        Q-->>W: Locked execution delivery
        W->>P: Atomic Ready/RetryScheduled -> Running
        alt Claim acquired
            W->>X: Execute with stable operation ID
            X-->>W: Result
            W->>P: Terminal or retry state
            opt Bounded expansion
                W->>P: Upsert deterministic children
                W->>Q: Enqueue children
            end
        else Duplicate or stale
            W-->>Q: Complete without re-execution
        end
        W->>R: Release lease
    else Quota unavailable
        S->>S: Retain candidate and yield
    end
```

## 10. State and data design

### Job state

```mermaid
stateDiagram-v2
    [*] --> Accepted
    Accepted --> Running: tasks materialized
    Running --> Completed: all tasks completed
    Running --> PartiallyCompleted: terminal mix includes dead letter
    Running --> Failed: job-level failure
    Accepted --> Cancelled
    Running --> Cancelled
    Completed --> [*]
    PartiallyCompleted --> [*]
    Failed --> [*]
    Cancelled --> [*]
```

### Task state

```mermaid
stateDiagram-v2
    [*] --> Ready: materialized
    Ready --> Running: atomic claim
    Running --> Completed: success
    Running --> RetryScheduled: transient failure
    RetryScheduled --> Running: delay + atomic claim
    Running --> DeadLettered: permanent or exhausted
    Ready --> Cancelled
    RetryScheduled --> Cancelled
    Completed --> [*]
    DeadLettered --> [*]
    Cancelled --> [*]
```

`Pending`, `Blocked`, and `Leased` remain reserved domain states for a general dependency resolver and durable scheduler lease model. The runnable reference moves atomically from `Ready` or `RetryScheduled` to `Running`.

### Relational model

```mermaid
erDiagram
    JOBS ||--o{ WORK_TASKS : contains
    JOBS {
        uuid id PK
        text tenant_id
        text idempotency_key
        text status
        timestamptz created_at
    }
    WORK_TASKS {
        uuid id PK
        uuid job_id FK
        text tenant_id
        text connector
        text resource
        text priority
        text status
        int depth
        int attempt
        uuid_array dependencies
        timestamptz available_at
        text last_error
    }
    INBOX_RECEIPTS {
        text message_id PK
        timestamptz received_at
    }
    OUTBOX_MESSAGES {
        uuid id PK
        text topic
        jsonb payload
        timestamptz dispatched_at
    }
```

The `(tenant_id, idempotency_key)` constraint stabilizes job admission. Task IDs derive from stable job/resource inputs. `TryStartTaskAsync` is a compare-and-set transition preventing concurrent or stale deliveries from repeating completed internal work.

Inbox and outbox tables reserve the production transaction boundary. The runnable slice publishes directly after database writes. Before production, activate an outbox relay and Event Hubs checkpoint store to close database-to-broker crash windows.

## 11. Scheduling and rate control

```text
1. Exclude tasks whose state or available-at time is not runnable.
2. Prefer urgent work while urgentBurst < maxUrgentBurst.
3. When the burst is exhausted and normal work exists, choose normal.
4. Add each active tenant's configured weight to its deficit.
5. Choose the largest deficit, with tenant ID as deterministic tie-breaker.
6. Choose that tenant's oldest task and decrement its deficit.
7. Atomically acquire tenant/connector quota and concurrency in Redis.
8. Dispatch only after acquisition succeeds.
```

```mermaid
flowchart LR
    S1["Scheduler A"] --> LUA["Atomic Redis script"]
    S2["Scheduler B"] --> LUA
    LUA --> T["Token window"]
    LUA --> C["Concurrency count"]
    LUA --> L["Expiring lease"]
    LUA -->|"grant / deny"| S1 & S2
    W["Worker"] -->|release| C
```

Weighted DRR controls relative opportunity; the token bucket controls an absolute downstream limit. The lease TTL recovers capacity after worker failure. Redis failure is fail-closed for dispatch, preserving quota safety while work remains durable.

With `maxUrgentBurst = 4`, at least one normal selection occurs after four urgent selections whenever normal work is runnable. This is a starvation bound, not a deadline guarantee.

## 12. Idempotency, retries, and DLQ

```mermaid
flowchart TD
    D["Broker delivery"] --> CLAIM{"Atomic claim?"}
    CLAIM -->|No| ACK["Complete stale delivery"]
    CLAIM -->|Yes| CALL["Call connector"]
    CALL --> CLASS{"Outcome"}
    CLASS -->|Success| DONE["Completed"]
    CLASS -->|Transient + attempts remain| DELAY["RetryScheduled\nbackoff + jitter"]
    DELAY --> Q["Schedule queue"]
    CLASS -->|Permanent or exhausted| DEAD["DeadLettered"]
    DEAD --> REVIEW["Review / controlled replay"]
```

Exactly-once transport is not promised. Safety comes from tenant idempotency keys, deterministic task IDs, unique constraints, an atomic execution claim, and stable external operation keys when a connector supports them. Only timeout, throttling, and explicitly transient responses qualify for retry.

## 13. Recursive fan-out and dependencies

Child creation is bounded by `MaxDepth` and maximum children per expansion. Child IDs are deterministic. The worst-case count is calculable:

```text
maximumTasks = roots * (fanout^(maxDepth + 1) - 1) / (fanout - 1)
```

For two roots, fan-out two, and depth two, the bound is fourteen tasks. Admission should reject a requested combination above the environment's task budget.

Dependencies are stored as task IDs. The demo exercises recursive children without cross-branch dependencies. General DAG support should atomically decrement an unresolved-dependency counter on predecessor completion instead of repeatedly scanning UUID arrays.

## 14. Backpressure and scaling

```mermaid
flowchart LR
    A["API limit"] --> B["Event retention"] --> C["Bounded ingress"] --> D["Schedule queue"] --> E["Bounded scheduler"] --> F["Quota gate"] --> G["Execution queues"] --> H["Worker concurrency"] --> I["Connector timeout"]
```

| Layer | Signal | Response |
|---|---|---|
| API | request/concurrency limit | reject with retry guidance |
| Event Hubs | partition lag and retention age | scale consumers; protect retention |
| Ingress | bounded channel occupancy | pause pulling |
| Schedule queue | count and oldest age | scale schedulers within limits |
| Scheduler | pending occupancy and quota denials | yield without spinning |
| Execution queues | urgent/normal depth and age | independent KEDA rules |
| Worker | leases and connector latency | cap concurrency |
| Connector | 429/503/timeouts | backoff and circuit-break |

```text
usefulConcurrency <= min(globalWorkerLimit, sum(tenantConnectorLimits), connectorCapacity)
```

Adding replicas beyond useful concurrency adds cost without throughput. Terraform allows workers from zero to thirty; load tests must tune thresholds, polling, CPU/memory, and maximum replicas together.

## 15. Failure analysis

| Failure | Expected behavior | Recovery signal |
|---|---|---|
| Duplicate request | Original job returned; no republish | Duplicate admission count |
| Event replay | Deterministic upsert prevents second logical task | Replay rate |
| Scheduler crash before dispatch | Broker lock expires and redelivers | Schedule queue age |
| Crash after quota acquisition | Expiring lease returns capacity | Lease expiry count |
| Duplicate execution delivery | Atomic claim rejects terminal/running state | Skipped delivery count |
| Worker crash during call | Redelivery; stable external key limits duplicate effect | Ambiguous-call trace |
| PostgreSQL outage | Admission/transitions fail; broker data remains | Availability and saturation |
| Redis outage | Dispatch fails closed; queues grow | Oldest work age |
| Service Bus outage | Event Hubs retains ingress | Ingress lag and send errors |
| Connector throttling | Bounded retry | Per-connector 429 ratio |
| Poison input | Terminal isolation | DLQ alert |
| Recursive explosion | Depth/fan-out guard rejects children | Validation metric |

## 16. Security architecture

```mermaid
flowchart TB
    subgraph External["External"]
        Caller["Caller"]
        Connector["Connector APIs"]
    end
    subgraph Platform["Platform trust boundary"]
        API["API auth + validation"]
        Apps["Container Apps identities"]
        Msg["Event Hubs + Service Bus"]
        Data["PostgreSQL + Redis"]
        KV["Key Vault"]
    end
    Caller -->|"TLS + tenant identity"| API --> Apps
    Apps -->|"managed identity + data RBAC"| Msg
    Apps -->|"secret reference + TLS"| Data
    KV -. "versionless references" .-> Apps
    Apps -->|"TLS + controlled egress"| Connector
```

- One identity per service prevents privilege union.
- Sender and receiver data-plane roles follow service responsibilities.
- Key Vault uses `Key Vault Secrets User`; registry access uses `AcrPull`.
- Logs omit payloads and credentials; high-cardinality tenant telemetry should be mapped or sampled.
- Terraform state contains generated credentials and requires an encrypted remote backend for shared use.
- Public reference endpoints are not the hardened production recommendation.

See the [threat model](../threat-model.md).

## 17. Observability and capacity

All services emit OpenTelemetry with W3C context. Azure exports to Application Insights; local services export through the collector to Jaeger and Prometheus.

| Signal | Purpose |
|---|---|
| dispatched tasks by priority | Throughput and priority mix |
| retries and dead letters | Dependency degradation and correctness |
| queue count plus oldest age | Backlog and SLO risk |
| Event Hubs consumer lag | Ingress health |
| quota denials and lease expiry | Capacity pressure and crashes |
| job terminal duration | User-facing outcome |

Alerts should use age and error ratios, not depth alone. For initial sizing:

```text
serviceRatePerWorker = workerConcurrency / meanConnectorLatencySeconds
requiredWorkers = ceil(arrivalRate / serviceRatePerWorker * headroomFactor)
```

Capacity review includes Event Hubs partitions/retention, Service Bus messaging units, PostgreSQL connections and write IOPS, Redis operations per dispatch, telemetry volume, and recursive task limits.

## 18. Delivery and production-readiness boundary

Terraform provisions infrastructure; the post-provision hook builds immutable images in ACR and updates Container Apps. CI validates .NET formatting/build/tests, Terraform, Dockerfiles, and Compose configuration. Application rollback uses the previous Container Apps revision. Schema evolution must follow expand/contract across two revisions.

Implemented and verified here:

- Weighted DRR, bounded urgent preference, and atomic Redis coordination.
- Stable job/task identities and atomic execution claim.
- Retry, poison isolation, terminal aggregation, and recursive children.
- Local stream, broker, state, cache, metrics, and traces.
- Azure adapters, identities, scoped RBAC, autoscaling, and valid Terraform.

Required before a specific deployment is called production-ready:

- Event Processor checkpointing with Blob Storage and partition ownership.
- Transactional outbox/inbox relay and retention jobs.
- Connector-specific idempotency and reconciliation.
- Authentication, authorization, entitlement lookup, and tenant policy storage.
- Dependency-counter resolution for general DAGs.
- Private networking, remote Terraform state, backup/restore and regional DR.
- Performance, soak, chaos, failover, penetration, and cost testing.
- Authenticated Terraform plan, Azure Policy, region, quota, and SKU review.

## 19. Code and decision map

| Concern | Implementation / record |
|---|---|
| Fair selection and retry delay | `src/Orchestrator.Domain/FairScheduler.cs` |
| State and contracts | `src/Orchestrator.Domain/Models.cs` |
| Processing workflows | `src/Orchestrator.Application/Workers.cs` |
| Deterministic fan-out | `src/Orchestrator.Application/TaskFactory.cs` |
| State and atomic claim | `src/Orchestrator.Infrastructure/PostgresJobStore.cs` |
| Atomic coordination | `src/Orchestrator.Infrastructure/RedisRateLimitCoordinator.cs` |
| Azure transports | `src/Orchestrator.Infrastructure/AzureTransports.cs` |
| Azure topology and RBAC | `infra/` |
| Messaging split | [ADR 0001](../adr/0001-event-hubs-vs-service-bus.md) |
| Priority | [ADR 0002](../adr/0002-priority-strategy.md) |
| Fairness and quotas | [ADR 0003](../adr/0003-tenant-fairness-and-rate-limiting.md) |
| Idempotency and failure | [ADR 0004](../adr/0004-idempotency-retries-and-dlq.md) |
| State ownership | [ADR 0005](../adr/0005-state-model.md) |
