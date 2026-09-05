# ADR 0005: PostgreSQL is authoritative; Redis is ephemeral

Status: Accepted

## Decision

Store jobs, tasks, attempts, dependencies, inbox receipts, and outbox messages in PostgreSQL. Store tokens, concurrency leases, and scheduler coordination in Redis.

## Rationale

The job model is relational: tasks belong to jobs, dependencies form a bounded DAG, transitions require constraints, and operators need ad-hoc diagnostics. PostgreSQL supports those needs and transactional writes. Redis provides low-latency atomic coordination but is not required to reconstruct business state.

## Consequences

Database throughput is protected with batching and indexed ready-task queries. Redis loss may temporarily reduce throughput, but it does not lose jobs. Very large DAGs may later justify partitioned tables or a document/event representation.
