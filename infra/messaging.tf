resource "azurerm_eventhub_namespace" "ingress" {
  name                         = "evhns-${local.base_name}-${random_string.suffix.result}"
  location                     = azurerm_resource_group.main.location
  resource_group_name          = azurerm_resource_group.main.name
  sku                          = "Standard"
  capacity                     = 1
  auto_inflate_enabled         = true
  maximum_throughput_units     = 4
  local_authentication_enabled = false
  minimum_tls_version          = "1.2"
  tags                         = local.tags
}

resource "azurerm_eventhub" "ingress" {
  name              = "work-ingress"
  namespace_id      = azurerm_eventhub_namespace.ingress.id
  partition_count   = 8
  message_retention = 7
}

resource "azurerm_eventhub_consumer_group" "orchestrator" {
  name                = "orchestrator"
  namespace_name      = azurerm_eventhub_namespace.ingress.name
  eventhub_name       = azurerm_eventhub.ingress.name
  resource_group_name = azurerm_resource_group.main.name
}

resource "azurerm_servicebus_namespace" "work" {
  name                         = "sb-${local.base_name}-${random_string.suffix.result}"
  location                     = azurerm_resource_group.main.location
  resource_group_name          = azurerm_resource_group.main.name
  sku                          = "Premium"
  capacity                     = 1
  premium_messaging_partitions = 1
  local_auth_enabled           = false
  minimum_tls_version          = "1.2"
  tags                         = local.tags
}

resource "azurerm_servicebus_queue" "work" {
  for_each                             = { schedule = 10, work-urgent = 10, work-normal = 10 }
  name                                 = each.key
  namespace_id                         = azurerm_servicebus_namespace.work.id
  max_delivery_count                   = each.value
  lock_duration                        = "PT2M"
  default_message_ttl                  = "P7D"
  dead_lettering_on_message_expiration = true
  max_size_in_megabytes                = 1024
}
