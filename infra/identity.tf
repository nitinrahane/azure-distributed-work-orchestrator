resource "azurerm_user_assigned_identity" "service" {
  for_each            = local.services
  name                = "id-${local.base_name}-${each.key}-${random_string.suffix.result}"
  location            = azurerm_resource_group.main.location
  resource_group_name = azurerm_resource_group.main.name
  tags                = local.tags
}

resource "azurerm_role_assignment" "acr_pull" {
  for_each           = local.services
  scope              = azurerm_container_registry.main.id
  role_definition_id = "/subscriptions/${data.azurerm_client_config.current.subscription_id}/providers/Microsoft.Authorization/roleDefinitions/7f951dda-4ed3-4680-a7ca-43fe172d538d"
  principal_id       = azurerm_user_assigned_identity.service[each.key].principal_id
  principal_type     = "ServicePrincipal"
}

resource "azurerm_role_assignment" "key_vault_reader" {
  for_each           = local.services
  scope              = azurerm_key_vault.main.id
  role_definition_id = "/subscriptions/${data.azurerm_client_config.current.subscription_id}/providers/Microsoft.Authorization/roleDefinitions/4633458b-17de-408a-b874-0445c86b69e6"
  principal_id       = azurerm_user_assigned_identity.service[each.key].principal_id
  principal_type     = "ServicePrincipal"
}

locals {
  eventhub_roles = {
    api-send        = { service = "api", role = "2b629674-e913-4c01-ae53-ef4638d8f975" }
    ingress-receive = { service = "ingress", role = "a638d3c7-ab3a-418d-83e6-5f17a39d4fde" }
  }
  servicebus_roles = {
    ingress-send      = { service = "ingress", role = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39" }
    scheduler-receive = { service = "scheduler", role = "4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0" }
    scheduler-send    = { service = "scheduler", role = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39" }
    worker-receive    = { service = "worker", role = "4f6d3b9b-027b-4f4c-9142-0e5a2a2247e0" }
    worker-send       = { service = "worker", role = "69a216fc-b8fb-44d8-bc22-1f3c2cd27a39" }
  }
}

resource "azurerm_role_assignment" "eventhub" {
  for_each           = local.eventhub_roles
  scope              = azurerm_eventhub_namespace.ingress.id
  role_definition_id = "/subscriptions/${data.azurerm_client_config.current.subscription_id}/providers/Microsoft.Authorization/roleDefinitions/${each.value.role}"
  principal_id       = azurerm_user_assigned_identity.service[each.value.service].principal_id
  principal_type     = "ServicePrincipal"
}

resource "azurerm_role_assignment" "servicebus" {
  for_each           = local.servicebus_roles
  scope              = azurerm_servicebus_namespace.work.id
  role_definition_id = "/subscriptions/${data.azurerm_client_config.current.subscription_id}/providers/Microsoft.Authorization/roleDefinitions/${each.value.role}"
  principal_id       = azurerm_user_assigned_identity.service[each.value.service].principal_id
  principal_type     = "ServicePrincipal"
}
