variable "region" {
  description = "AWS region. Frankfurt: low latency from Eastern Europe."
  type        = string
  default     = "eu-central-1"
}

variable "name" {
  description = "Name prefix for all resources."
  type        = string
  default     = "rendezvous"
}

variable "instance_type" {
  description = "Graviton (arm64) instance type; the AMI and the server build are arm64."
  type        = string
  default     = "t4g.small"

  validation {
    condition     = can(regex("^(t4g|c[6-8]g|m[6-8]g|r[6-8]g)[a-z]*\\.", var.instance_type))
    error_message = "Must be a Graviton (arm64) instance type, e.g. t4g.small."
  }
}

variable "game_port" {
  description = "UDP port for lobby, introductions and relay. game_port + 1 is the NAT probe port."
  type        = number
  default     = 7000
}

variable "health_port" {
  description = "TCP port of the server's /healthz endpoint (load balancer health checks only)."
  type        = number
  default     = 8081
}

variable "github_repository" {
  description = "owner/repo allowed to deploy via GitHub Actions OIDC. Empty = no CI role."
  type        = string
  default     = ""
}

variable "create_github_oidc_provider" {
  description = "Create the account-wide GitHub OIDC provider (false if the account already has one)."
  type        = bool
  default     = true
}
