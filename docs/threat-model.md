# Threat model

## Assets and trust boundaries

Assets include tenant job payloads, connector credentials, job state, rate-limit policy, queue messages, telemetry, and replay capability. Trust boundaries exist at the public API, each broker, the scheduler/worker boundary, external connectors, the management plane, and telemetry export.

| Threat | Control |
|---|---|
| Tenant impersonation | Authenticate callers with Entra ID; derive tenant identity from verified claims rather than request bodies |
| Cross-tenant data exposure | Tenant key on every state/queue operation, authorization at status endpoints, tenant-safe structured logging |
| Duplicate or replayed submission | Tenant-scoped idempotency keys, deterministic task IDs, bounded retention |
| Queue message tampering | Managed identity, RBAC-only messaging, TLS, schema validation |
| Scheduler resource exhaustion | Admission limits, bounded channels, maximum fan-out/depth, payload-size limits |
| Quota bypass through scaling | Central atomic Redis gate before every dispatch |
| Poison-message loop | Bounded retries, classification, DLQ quarantine, audited replay |
| Secret disclosure | Key Vault references, no broker keys, protected Terraform state, log redaction |
| SSRF through connector target | Connector allowlist, fixed base addresses, egress firewall/private networking |
| Telemetry cardinality/cost attack | Avoid raw resource IDs in metric dimensions; sample traces and cap attributes |

## Production additions

Add API authentication/authorization, schema signatures for cross-boundary messages, private endpoints, egress allowlisting, Defender for Cloud, image signing and admission policy, central audit retention, and automated credential rotation before handling sensitive workloads.
