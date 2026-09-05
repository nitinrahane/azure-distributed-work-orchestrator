# Contributing

Keep changes small, testable, and explicit about distributed-systems tradeoffs.

1. Open an issue describing the behavior or architecture decision.
2. Add or update tests before changing scheduling, retries, state transitions, or idempotency behavior.
3. Run .NET build/tests, Terraform format/validation, and `docker compose config`.
4. Update an ADR when a decision changes; do not rewrite accepted history silently.
5. Never commit credentials, tenant payloads, Terraform state, or production telemetry.
