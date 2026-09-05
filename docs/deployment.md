# Optional Azure deployment

Local Docker Compose is the default experience. Azure deployment is optional and creates billable resources.

## Prerequisites

- Azure CLI and Azure Developer CLI
- Terraform 1.9 or later
- `jq`, Docker, and permission to create role assignments
- An Azure subscription whose policies allow the selected services and region

The deploying identity needs resource creation permissions plus `Microsoft.Authorization/roleAssignments/write` at the target scope. Review regional availability and quota for Container Apps, Service Bus Premium, PostgreSQL Flexible Server, and Azure Managed Redis before provisioning.

## Review before applying

```bash
azd auth login
azd env new dev
azd env set AZURE_LOCATION eastus2

terraform -chdir=infra init
terraform -chdir=infra plan \
  -var environment_name=dev \
  -var location=eastus2
```

The checked-in backend is local for approachability. Teams should configure an encrypted Azure Storage backend with locking and restricted RBAC before collaborative use. Terraform state contains generated database and Redis credentials; protect it accordingly.

## Provision and deploy

```bash
azd up
```

Provisioning uses public placeholder images first. The `postprovision` hook then builds each service in ACR, grants the workload identity registry access, and updates the Container App image. This avoids storing registry passwords and avoids an infrastructure/image circular dependency.

## Security profile

- Event Hubs and Service Bus disable local/SAS authentication; applications use workload identity and scoped data roles.
- Container images use user-assigned managed identities for ACR pulls and Azure SDK authentication.
- PostgreSQL and Azure Managed Redis credentials are generated, stored in Key Vault, and injected as Container Apps secret references.
- Key Vault uses RBAC, soft delete, and purge protection.
- TLS 1.2 or later is enforced for messaging; database and Redis clients require TLS.
- Application Insights receives OpenTelemetry traces and metrics through its connection string stored as a Container Apps secret.

For a hardened production environment, add VNet integration, private endpoints, private DNS zones, an egress firewall, zone-redundant data SKUs, customer-managed state encryption, and split identities per connector boundary. The current defaults keep the reference deployable and understandable.

## Cost controls

Service Bus Premium and Azure Managed Redis do not scale to zero. Keep Azure deployment short-lived for evaluation. The API retains one warm replica; execution workers can scale to zero. Set budgets and alerts before provisioning.

## Teardown

Review the selected environment before deletion:

```bash
azd env get-values
azd down
```

Purge protection intentionally retains the Key Vault after soft deletion. Remove retained resources only through your organization’s approved process.
