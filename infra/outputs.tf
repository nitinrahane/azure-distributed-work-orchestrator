output "AZURE_RESOURCE_GROUP" { value = azurerm_resource_group.main.name }
output "AZURE_CONTAINER_REGISTRY_NAME" { value = azurerm_container_registry.main.name }
output "AZURE_CONTAINER_REGISTRY_ENDPOINT" { value = azurerm_container_registry.main.login_server }
output "AZURE_KEY_VAULT_NAME" { value = azurerm_key_vault.main.name }
output "AZURE_LOG_ANALYTICS_WORKSPACE_ID" { value = azurerm_log_analytics_workspace.main.id }
output "API_URL" { value = "https://${azurerm_container_app.service["api"].ingress[0].fqdn}" }
output "CONTAINER_APP_NAMES" { value = { for key, app in azurerm_container_app.service : key => app.name } }
