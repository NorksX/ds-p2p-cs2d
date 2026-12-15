# Instance role: Session Manager instead of SSH, CloudWatch agent for logs, read the release.
module "instance_role" {
  source  = "terraform-aws-modules/iam/aws//modules/iam-role"
  version = "~> 6.11"

  name                    = "${var.name}-instance"
  use_name_prefix         = false
  create_instance_profile = true

  trust_policy_permissions = {
    ec2 = {
      actions    = ["sts:AssumeRole"]
      principals = [{ type = "Service", identifiers = ["ec2.amazonaws.com"] }]
    }
  }

  policies = {
    ssm      = "arn:aws:iam::aws:policy/AmazonSSMManagedInstanceCore"
    cw_agent = "arn:aws:iam::aws:policy/CloudWatchAgentServerPolicy"
  }

  create_inline_policy = true
  inline_policy_permissions = {
    ReleaseArtifact = { actions = ["s3:GetObject"], resources = ["${module.releases.s3_bucket_arn}/releases/*"] }
    ReleasePointer  = { actions = ["ssm:GetParameter"], resources = [aws_ssm_parameter.release.arn] }
  }
}

# ---------------------------------------------------------------- GitHub Actions (OIDC, no keys)

locals {
  github_enabled = var.github_repository != ""
}

module "github_oidc" {
  source  = "terraform-aws-modules/iam/aws//modules/iam-oidc-provider"
  version = "~> 6.11"

  create = local.github_enabled && var.create_github_oidc_provider
}

module "deploy_role" {
  source  = "terraform-aws-modules/iam/aws//modules/iam-role"
  version = "~> 6.11"

  create          = local.github_enabled
  name            = "${var.name}-deploy"
  use_name_prefix = false

  # Only the deploy job of this repository's protected "production" environment.
  enable_github_oidc = true
  oidc_subjects      = ["${var.github_repository}:environment:production"]

  create_inline_policy = true
  inline_policy_permissions = {
    UploadRelease = { actions = ["s3:PutObject", "s3:GetObject"], resources = ["${module.releases.s3_bucket_arn}/releases/*"] }
    PointRelease  = { actions = ["ssm:PutParameter", "ssm:GetParameter"], resources = [aws_ssm_parameter.release.arn] }
    RollInstances = {
      actions   = ["autoscaling:StartInstanceRefresh", "autoscaling:CancelInstanceRefresh", "autoscaling:SetDesiredCapacity"]
      resources = [module.asg.autoscaling_group_arn]
    }
    Describe = {
      actions   = ["autoscaling:DescribeAutoScalingGroups", "autoscaling:DescribeInstanceRefreshes"]
      resources = ["*"]
    }
  }
}
