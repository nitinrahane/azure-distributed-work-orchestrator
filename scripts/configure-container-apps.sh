#!/bin/sh
set -eu

: "${AZURE_CONTAINER_REGISTRY_NAME:?AZURE_CONTAINER_REGISTRY_NAME is required}"
: "${AZURE_CONTAINER_REGISTRY_ENDPOINT:?AZURE_CONTAINER_REGISTRY_ENDPOINT is required}"
: "${AZURE_RESOURCE_GROUP:?AZURE_RESOURCE_GROUP is required}"

for service in api ingress scheduler worker; do
  app_name="$(terraform -chdir=infra output -json CONTAINER_APP_NAMES | jq -r --arg service "$service" '.[$service]')"
  az acr build --registry "$AZURE_CONTAINER_REGISTRY_NAME" --image "$service:latest" --file "src/Orchestrator.$(printf '%s' "$service" | awk '{print toupper(substr($0,1,1)) substr($0,2)}')/Dockerfile" .
  identity_id="$(az containerapp identity show --name "$app_name" --resource-group "$AZURE_RESOURCE_GROUP" --query 'userAssignedIdentities | keys(@)[0]' -o tsv)"
  az containerapp registry set --name "$app_name" --resource-group "$AZURE_RESOURCE_GROUP" --server "$AZURE_CONTAINER_REGISTRY_ENDPOINT" --identity "$identity_id"
  az containerapp update --name "$app_name" --resource-group "$AZURE_RESOURCE_GROUP" --image "$AZURE_CONTAINER_REGISTRY_ENDPOINT/$service:latest"
done
