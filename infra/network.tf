# Two public subnets in two AZs (the NLB needs two; the ASG can replace the instance in either).
# Instances get a public IP for outbound only (packages, SSM, CloudWatch, S3); inbound, their
# security group accepts nothing but traffic forwarded by the load balancer.

data "aws_availability_zones" "available" {
  state = "available"
}

module "vpc" {
  source  = "terraform-aws-modules/vpc/aws"
  version = "~> 6.9"

  name                    = var.name
  cidr                    = "10.40.0.0/24"
  azs                     = slice(data.aws_availability_zones.available.names, 0, 2)
  public_subnets          = ["10.40.0.0/26", "10.40.0.64/26"]
  map_public_ip_on_launch = true
}

module "instance_sg" {
  source  = "terraform-aws-modules/security-group/aws"
  version = "~> 6.0"

  name        = "${var.name}-instance"
  description = "Rendezvous server: only traffic forwarded by the load balancer"
  vpc_id      = module.vpc.vpc_id

  # UDP target groups preserve the player's ip:port, but referencing the NLB's security group
  # still matches what it forwards, so players cannot reach the instance directly.
  ingress_rules = {
    game = {
      description                  = "Game UDP via the load balancer"
      ip_protocol                  = "udp"
      from_port                    = var.game_port
      to_port                      = var.game_port + 1
      referenced_security_group_id = module.nlb.security_group_id
    }
    health = {
      description                  = "Health checks from the load balancer"
      from_port                    = var.health_port
      to_port                      = var.health_port
      referenced_security_group_id = module.nlb.security_group_id
    }
  }
  egress_rules = {
    all = {
      description = "Replies to players, packages, SSM, CloudWatch, S3"
      ip_protocol = "-1"
      cidr_ipv4   = "0.0.0.0/0"
    }
  }
}
