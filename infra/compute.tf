resource "azurerm_container_app" "service" {
  for_each                     = local.services
  name                         = "ca-${local.base_name}-${each.key}-${random_string.suffix.result}"
  container_app_environment_id = azurerm_container_app_environment.main.id
  resource_group_name          = azurerm_resource_group.main.name
  revision_mode                = "Single"

  identity {
    type         = "UserAssigned"
    identity_ids = [azurerm_user_assigned_identity.service[each.key].id]
  }

  secret {
    name                = "postgres-connection"
    identity            = azurerm_user_assigned_identity.service[each.key].id
    key_vault_secret_id = azurerm_key_vault_secret.postgres.versionless_id
  }
  secret {
    name                = "redis-connection"
    identity            = azurerm_user_assigned_identity.service[each.key].id
    key_vault_secret_id = azurerm_key_vault_secret.redis.versionless_id
  }
  secret {
    name                = "applicationinsights-connection"
    identity            = azurerm_user_assigned_identity.service[each.key].id
    key_vault_secret_id = azurerm_key_vault_secret.application_insights.versionless_id
  }

  template {
    min_replicas                = each.value.min
    max_replicas                = each.value.max
    cooldown_period_in_seconds  = 120
    polling_interval_in_seconds = 15

    container {
      name   = each.key
      image  = "mcr.microsoft.com/azuredocs/containerapps-helloworld:latest"
      cpu    = each.value.cpu
      memory = each.value.memory

      env {
        name  = "ASPNETCORE_URLS"
        value = "http://+:8080"
      }
      env {
        name  = "INFRASTRUCTURE_MODE"
        value = "Azure"
      }
      env {
        name        = "POSTGRES_CONNECTION"
        secret_name = "postgres-connection"
      }
      env {
        name        = "REDIS_CONNECTION"
        secret_name = "redis-connection"
      }
      env {
        name        = "APPLICATIONINSIGHTS_CONNECTION_STRING"
        secret_name = "applicationinsights-connection"
      }
      env {
        name  = "AZURE_CLIENT_ID"
        value = azurerm_user_assigned_identity.service[each.key].client_id
      }
      env {
        name  = "EVENTHUB_NAMESPACE"
        value = "${azurerm_eventhub_namespace.ingress.name}.servicebus.windows.net"
      }
      env {
        name  = "EVENTHUB_NAME"
        value = azurerm_eventhub.ingress.name
      }
      env {
        name  = "EVENTHUB_CONSUMER_GROUP"
        value = azurerm_eventhub_consumer_group.orchestrator.name
      }
      env {
        name  = "SERVICEBUS_NAMESPACE"
        value = "${azurerm_servicebus_namespace.work.name}.servicebus.windows.net"
      }

      liveness_probe {
        transport               = "HTTP"
        port                    = 8080
        path                    = "/health"
        interval_seconds        = 30
        timeout                 = 5
        failure_count_threshold = 3
        initial_delay           = 10
      }
      readiness_probe {
        transport               = "HTTP"
        port                    = 8080
        path                    = "/ready"
        interval_seconds        = 10
        timeout                 = 5
        failure_count_threshold = 3
        success_count_threshold = 1
        initial_delay           = 5
      }
    }

    dynamic "http_scale_rule" {
      for_each = each.key == "api" ? [1] : []
      content {
        name                = "http"
        concurrent_requests = 50
      }
    }

    dynamic "custom_scale_rule" {
      for_each = each.key == "ingress" ? [1] : []
      content {
        name             = "eventhub-lag"
        custom_rule_type = "azure-eventhub"
        identity_id      = azurerm_user_assigned_identity.service[each.key].id
        metadata         = { eventHubNamespace = azurerm_eventhub_namespace.ingress.name, eventHubName = azurerm_eventhub.ingress.name, consumerGroup = azurerm_eventhub_consumer_group.orchestrator.name, unprocessedEventThreshold = "100" }
      }
    }

    dynamic "custom_scale_rule" {
      for_each = contains(["scheduler", "worker"], each.key) ? [1] : []
      content {
        name             = "servicebus-depth"
        custom_rule_type = "azure-servicebus"
        identity_id      = azurerm_user_assigned_identity.service[each.key].id
        metadata         = { namespace = azurerm_servicebus_namespace.work.name, queueName = each.key == "scheduler" ? "schedule" : "work-normal", messageCount = "10" }
      }
    }
  }

  dynamic "ingress" {
    for_each = each.value.external ? [1] : []
    content {
      external_enabled           = true
      target_port                = 8080
      allow_insecure_connections = false
      traffic_weight {
        latest_revision = true
        percentage      = 100
      }
    }
  }

  tags       = merge(local.tags, { "azd-service-name" = each.key })
  depends_on = [azurerm_role_assignment.key_vault_reader, azurerm_role_assignment.eventhub, azurerm_role_assignment.servicebus]

  lifecycle {
    ignore_changes = [template[0].container[0].image, registry]
  }
}
