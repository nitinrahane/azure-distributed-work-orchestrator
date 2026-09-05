variable "environment_name" {
  type        = string
  description = "Short azd environment name."
}
variable "location" {
  type        = string
  description = "Azure region."
  default     = "eastus2"
}
variable "tags" {
  type        = map(string)
  description = "Additional resource tags."
  default     = {}
}
variable "postgres_sku" {
  type    = string
  default = "B_Standard_B2s"
}
variable "redis_sku" {
  type    = string
  default = "Balanced_B0"
}

locals {
  base_name = lower(replace("adwo-${var.environment_name}", "_", "-"))
  compact   = substr(lower(replace(local.base_name, "-", "")), 0, 16)
  tags      = merge(var.tags, { "azd-env-name" = var.environment_name, workload = "distributed-work-orchestrator" })
  services = {
    api       = { min = 1, max = 10, external = true, cpu = 0.5, memory = "1Gi" }
    ingress   = { min = 1, max = 10, external = false, cpu = 0.5, memory = "1Gi" }
    scheduler = { min = 1, max = 10, external = false, cpu = 0.5, memory = "1Gi" }
    worker    = { min = 0, max = 30, external = false, cpu = 0.5, memory = "1Gi" }
  }
}
