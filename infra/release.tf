# Releases: the deploy script uploads releases/<git-sha>.tar.gz and points this parameter at it.
# Instances read the pointer at boot. Rollback = point back and refresh.

data "aws_caller_identity" "current" {}

module "releases" {
  source  = "terraform-aws-modules/s3-bucket/aws"
  version = "~> 5.18"

  bucket        = "${var.name}-releases-${data.aws_caller_identity.current.account_id}"
  force_destroy = true # only build outputs; they can be rebuilt

  attach_deny_insecure_transport_policy = true
}

resource "aws_ssm_parameter" "release" {
  name  = "/${var.name}/release"
  type  = "String"
  value = "none"

  lifecycle {
    ignore_changes = [value] # owned by the deploy script
  }
}
