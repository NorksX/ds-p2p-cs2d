# One instance in an Auto Scaling group: lobby and relay state are in memory, so everyone must reach
# the same process. The group replaces a failed instance and swaps it on deploy. Starts at 0; deploy sets 1.

data "aws_ssm_parameter" "al2023_arm64" {
  name = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-arm64"
}

locals {
  user_data = templatefile("${path.module}/templates/user-data.sh.tftpl", {
    region            = var.region
    releases_bucket   = module.releases.s3_bucket_id
    release_parameter = aws_ssm_parameter.release.name
    cw_agent_param    = aws_ssm_parameter.cw_agent_config.name
    systemd_unit = templatefile("${path.module}/templates/rendezvous.service.tftpl", {
      game_port   = var.game_port
      health_port = var.health_port
    })
  })
}

module "asg" {
  source  = "terraform-aws-modules/autoscaling/aws"
  version = "~> 9.3"

  name                = var.name
  vpc_zone_identifier = module.vpc.public_subnets
  traffic_source_attachments = {
    for key, tg in module.nlb.target_groups : key => { traffic_source_identifier = tg.arn }
  }

  min_size                        = 0
  max_size                        = 2 # room for one extra instance during a deploy
  desired_capacity                = 0
  ignore_desired_capacity_changes = true # set by the deploy script

  health_check_type         = "ELB"
  health_check_grace_period = 120

  # Launch before terminate: a replacement must pass the health check before the old
  # instance goes away (for deploys, failures and rebalancing alike).
  instance_maintenance_policy = {
    min_healthy_percentage = 100
    max_healthy_percentage = 200
  }
  instance_refresh = {
    strategy = "Rolling"
    preferences = {
      min_healthy_percentage = 100
      max_healthy_percentage = 200
      auto_rollback          = true
    }
  }

  # Launch template (IMDSv2-only is the module default)
  launch_template_name     = var.name
  update_default_version   = true
  image_id                 = data.aws_ssm_parameter.al2023_arm64.insecure_value
  instance_type            = var.instance_type
  security_groups          = [module.instance_sg.id]
  iam_instance_profile_arn = module.instance_role.instance_profile_arn
  enable_monitoring        = false

  block_device_mappings = [{
    device_name = "/dev/xvda"
    ebs         = { volume_type = "gp3", volume_size = 8, encrypted = true }
  }]

  user_data = base64encode(local.user_data)
}
