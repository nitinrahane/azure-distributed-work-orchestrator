# Azure Distributed Work Orchestrator

Case study: https://nitinrahane.com/projects/azure-distributed-work-orchestrator


[![CI](https://github.com/nitinrahane/azure-distributed-work-orchestrator/actions/workflows/ci.yml/badge.svg)](https://github.com/nitinrahane/azure-distributed-work-orchestrator/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)
[![Terraform](https://img.shields.io/badge/Terraform-1.16-844FBA)](https://www.terraform.io/)
[![Azure](https://img.shields.io/badge/Azure-Container_Apps-0078D4)](https://azure.microsoft.com/products/container-apps/)

A production-oriented reference implementation for coordinating rate-limited work across many SaaS tenants. It demonstrates the decisions that become difficult at scale: fairness, urgent work, recursive fan-out, backpressure, idempotency, retries, dead-letter handling, observability, and cost-aware horizontal scaling.

## Why this project exists

Queue consumers are easy to build. A fair multi-tenant work platform is not.

If one tenant submits a million tasks while another submits ten urgent tasks, the system must protect shared capacity without starving either tenant. If connector quotas differ per tenant, scaling workers alone makes the problem worse. This implementation makes those constraints explicit and testable.

## Architecture at a glance

```mermaid
flowchart LR
    C[Clients] --> API[Work API]
    API --> EH[Event Hubs ingress]
    EH --> IP[Ingress processor]
    IP --> SQ[Service Bus schedule queue]
    SQ --> TS[Tenant-aware scheduler]
    TS <--> R[(Redis token buckets + leases)]
    TS <--> P[(PostgreSQL job state)]
    TS --> UQ[Urgent queue]
    TS --> NQ[Normal queue]
    UQ --> W[Execution workers]
    NQ --> W
    W --> X[External connectors]
    W --> P
    W -. child tasks .-> SQ
    UQ -. exhausted .-> DLQ[Dead-letter queue]
    NQ -. exhausted .-> DLQ
    API & IP & TS & W --> OT[OpenTelemetry / Application Insights]
```

Azure is the production target. Local development uses protocol-appropriate open-source services:

| Capability | Azure | Local |
|---|---|---|
| Streaming ingress | Event Hubs | Redpanda |
| Stateful work queues | Service Bus Premium | RabbitMQ quorum queues |
| Workload runtime | Container Apps + KEDA | Docker Compose |
| Coordination and quotas | Azure Managed Redis | Redis |
| Durable state | PostgreSQL Flexible Server | PostgreSQL |
| Telemetry | Application Insights | OTel Collector + Jaeger + Prometheus + Grafana |

## Architecture decisions that matter

- **Fairness:** weighted deficit round-robin chooses among active tenants, rather than allowing broker arrival order to become the scheduling policy.
- **Rate limits:** Redis executes atomic per-tenant/per-connector token-bucket and concurrency-lease operations across every scheduler replica.
- **Priority without starvation:** urgent tasks receive a bounded burst; normal work gets a reserved dispatch opportunity after the burst limit.
- **Backpressure:** bounded channels, limited broker prefetch, admission limits, and KEDA scaling prevent unbounded memory growth.
- **Idempotency:** a tenant-scoped idempotency key, deterministic task IDs, unique database constraints, and an atomic execution claim make duplicate delivery safe.
- **Bounded recursion:** child tasks carry depth and dependency metadata; maximum depth and fan-out are enforced at the task factory.
- **Failure isolation:** transient responses use exponential backoff with jitter; non-retryable or exhausted work is dead-lettered for controlled replay.

The formal [engineering architecture and design](docs/architecture/engineering-design.md) covers requirements, invariants, component boundaries, processing sequences, state and data models, scaling, security, capacity, failure analysis, and production-readiness gaps. A shorter [diagram overview](docs/architecture/architecture.md) and the [architecture decision records](docs/adr/) support focused review.

## Run it locally

Requirements: Docker Desktop with Compose v2, plus `curl` and `jq` for the demo.

```bash
docker compose up --build -d
./scripts/demo.sh
```

Useful endpoints:

- API and status: <http://localhost:8080>
- RabbitMQ management: <http://localhost:15672> (`guest` / `guest`)
- Jaeger traces: <http://localhost:16686>
- Prometheus: <http://localhost:9090>
- Grafana: <http://localhost:3000>

The demo submits normal, urgent, duplicate, transient-failure, poison, and recursive-expansion work. Stop the stack with `docker compose down`; add `-v` only when you intentionally want to delete local data.

### Submit one job

```bash
curl -i http://localhost:8080/jobs \
  -H 'content-type: application/json' \
  -d '{
    "tenantId": "tenant-a",
    "idempotencyKey": "catalog-refresh-001",
    "connector": "synthetic-catalog",
    "resources": ["products/100", "products/200/expand"],
    "priority": "Normal",
    "maxDepth": 2
  }'
```

Resubmit the same tenant and idempotency key: the API returns the original job with `duplicate: true` and does not republish it.

## Solution structure

```text
src/
  Orchestrator.Api             HTTP admission and status
  Orchestrator.Ingress         Event normalization
  Orchestrator.Scheduler       Fair admission and dispatch
  Orchestrator.Worker          Connector execution and fan-out
  Orchestrator.Domain          State, policies, scheduling algorithm
  Orchestrator.Application     Ports and background workflows
  Orchestrator.Infrastructure  Azure and local adapters
tests/
  Orchestrator.Domain.Tests
infra/                         AZD-compatible Terraform
docs/                          Diagrams, ADRs, deployment and operations
```

## Build and test

```bash
dotnet restore
dotnet build -c Release --no-restore
dotnet test -c Release --no-build

terraform -chdir=infra init -backend=false
terraform -chdir=infra fmt -check -recursive
terraform -chdir=infra validate
```

## Optional Azure deployment

Nothing needs to be deployed to Azure to explore the project. If you choose to deploy it, the Terraform configuration provisions Container Apps, ACR, Event Hubs, Service Bus Premium, PostgreSQL, Azure Managed Redis, Key Vault, workload identities, RBAC, Log Analytics, and Application Insights.

```bash
azd auth login
azd env new dev
azd env set AZURE_LOCATION eastus2
azd up
```

`azd up` can create billable resources. Review [the deployment guide](docs/deployment.md), region availability, policy assignments, quotas, and a Terraform plan first.

## What this repository demonstrates

- Distributed systems and event-driven architecture
- Modern .NET worker and minimal API patterns
- Azure-native identity, messaging, observability, and autoscaling
- Explicit consistency, failure, fairness, and cost tradeoffs
- Terraform infrastructure with current AzureRM resources
- Operability through health probes, telemetry, DLQ procedures, and runbooks

## Further reading

- [Architecture and sequence diagrams](docs/architecture/architecture.md)
- [Engineering architecture and design](docs/architecture/engineering-design.md)
- [ADRs](docs/adr/)
- [Threat model](docs/threat-model.md)
- [Operations runbook](docs/runbooks/operations.md)
- [Azure deployment](docs/deployment.md)
- [Contributing](CONTRIBUTING.md)

## License

MIT
