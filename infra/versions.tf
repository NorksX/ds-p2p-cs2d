terraform {
  required_version = ">= 1.10"

  required_providers {
    aws = { source = "hashicorp/aws", version = "~> 6.56" }
  }

  # Local state: one person applies this for a test session and destroys it afterwards.
  # For shared use, add an S3 backend here (bucket + use_lockfile = true).
}

provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project   = "ds-p2p-cs2d"
      Service   = "rendezvous"
      ManagedBy = "terraform"
    }
  }
}
