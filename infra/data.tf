resource "random_password" "postgres" {
  length           = 32
  special          = true
  override_special = "!#%*()-_=+[]{}"
}

resource "azurerm_postgresql_flexible_server" "main" {
  name                          = "psql-${local.base_name}-${random_string.suffix.result}"
  location                      = azurerm_resource_group.main.location
  resource_group_name           = azurerm_resource_group.main.name
  version                       = "17"
  administrator_login           = "orchestrator_admin"
  administrator_password        = random_password.postgres.result
  sku_name                      = var.postgres_sku
  storage_mb                    = 32768
  backup_retention_days         = 7
  geo_redundant_backup_enabled  = false
  public_network_access_enabled = true
  tags                          = local.tags
}

resource "azurerm_postgresql_flexible_server_database" "main" {
  name      = "orchestrator"
  server_id = azurerm_postgresql_flexible_server.main.id
  charset   = "UTF8"
  collation = "en_US.utf8"
}

resource "azurerm_managed_redis" "coordination" {
  name                      = "redis-${local.base_name}-${random_string.suffix.result}"
  location                  = azurerm_resource_group.main.location
  resource_group_name       = azurerm_resource_group.main.name
  sku_name                  = var.redis_sku
  high_availability_enabled = true
  public_network_access     = "Enabled"
  default_database {
    access_keys_authentication_enabled = true
    client_protocol                    = "Encrypted"
    clustering_policy                  = "OSSCluster"
    eviction_policy                    = "NoEviction"
  }
  tags = local.tags
}

resource "azurerm_key_vault" "main" {
  name                          = "kv-${local.compact}-${random_string.suffix.result}"
  location                      = azurerm_resource_group.main.location
  resource_group_name           = azurerm_resource_group.main.name
  tenant_id                     = data.azurerm_client_config.current.tenant_id
  sku_name                      = "standard"
  rbac_authorization_enabled    = true
  soft_delete_retention_days    = 7
  purge_protection_enabled      = true
  public_network_access_enabled = true
  tags                          = local.tags
}

resource "azurerm_role_assignment" "deployer_key_vault" {
  scope                = azurerm_key_vault.main.id
  role_definition_name = "Key Vault Secrets Officer"
  principal_id         = data.azurerm_client_config.current.object_id
}

resource "azurerm_key_vault_secret" "postgres" {
  name         = "postgres-connection"
  value        = "Host=${azurerm_postgresql_flexible_server.main.fqdn};Port=5432;Database=${azurerm_postgresql_flexible_server_database.main.name};Username=${azurerm_postgresql_flexible_server.main.administrator_login};Password=${random_password.postgres.result};SSL Mode=Require;Trust Server Certificate=false;GSS Encryption Mode=Disable"
  key_vault_id = azurerm_key_vault.main.id
  depends_on   = [azurerm_role_assignment.deployer_key_vault]
}

resource "azurerm_key_vault_secret" "redis" {
  name         = "redis-connection"
  value        = "${azurerm_managed_redis.coordination.hostname}:${azurerm_managed_redis.coordination.default_database[0].port},password=${azurerm_managed_redis.coordination.default_database[0].primary_access_key},ssl=true,abortConnect=false"
  key_vault_id = azurerm_key_vault.main.id
  depends_on   = [azurerm_role_assignment.deployer_key_vault]
}

resource "azurerm_key_vault_secret" "application_insights" {
  name         = "applicationinsights-connection"
  value        = azurerm_application_insights.main.connection_string
  key_vault_id = azurerm_key_vault.main.id
  depends_on   = [azurerm_role_assignment.deployer_key_vault]
}
