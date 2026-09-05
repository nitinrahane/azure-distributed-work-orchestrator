#!/bin/sh
set -eu

api="${API_URL:-http://localhost:8080}"
submit() {
  curl -fsS "$api/jobs" -H 'content-type: application/json' -d "$1"
}

normal='{"tenantId":"tenant-a","idempotencyKey":"demo-normal-001","connector":"synthetic-catalog","resources":["products/100","products/200/expand"],"priority":"Normal","maxDepth":2}'
urgent='{"tenantId":"tenant-b","idempotencyKey":"demo-urgent-001","connector":"synthetic-search","resources":["index/urgent-1","index/urgent-2"],"priority":"Urgent","maxDepth":1}'
failure='{"tenantId":"tenant-c","idempotencyKey":"demo-failures-001","connector":"synthetic-files","resources":["files/transient","files/poison"],"priority":"Normal","maxDepth":1}'

job="$(submit "$normal")"
printf 'Normal job: %s\n' "$job"
printf 'Duplicate response: %s\n' "$(submit "$normal")"
printf 'Urgent job: %s\n' "$(submit "$urgent")"
printf 'Failure-path job: %s\n' "$(submit "$failure")"

job_id="$(printf '%s' "$job" | jq -r .jobId)"
printf 'Track the normal job: %s/jobs/%s\n' "$api" "$job_id"
printf 'Jaeger: http://localhost:16686 | Grafana: http://localhost:3000 | RabbitMQ: http://localhost:15672\n'
