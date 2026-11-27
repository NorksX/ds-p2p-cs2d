# The public entry point: a Network Load Balancer with two UDP listeners.
#   game_port     lobby, introductions, relay
#   game_port + 1 NAT probe (the second port lets clients tell cone from symmetric NAT)
# Both forward to the same instance. The health check hits /healthz, which only answers 200
# if the UDP service itself responds, so a hung server is taken out and replaced.

locals {
  udp_ports = {
    rendezvous = var.game_port
    probe      = var.game_port + 1
  }
}

module "nlb" {
  source  = "terraform-aws-modules/alb/aws"
  version = "~> 10.5"

  name                             = var.name
  load_balancer_type               = "network"
  vpc_id                           = module.vpc.vpc_id
  subnets                          = module.vpc.public_subnets
  enable_cross_zone_load_balancing = true
  enable_deletion_protection       = false # short-lived test stack: apply, test, destroy

  security_group_ingress_rules = {
    game = {
      description = "Players: rendezvous/relay and NAT probe"
      ip_protocol = "udp"
      from_port   = var.game_port
      to_port     = var.game_port + 1
      cidr_ipv4   = "0.0.0.0/0"
    }
  }
  security_group_egress_rules = {
    game = {
      description = "Forward game UDP to the instances"
      ip_protocol = "udp"
      from_port   = var.game_port
      to_port     = var.game_port + 1
      cidr_ipv4   = module.vpc.vpc_cidr_block
    }
    health = {
      description = "Health checks"
      ip_protocol = "tcp"
      from_port   = var.health_port
      to_port     = var.health_port
      cidr_ipv4   = module.vpc.vpc_cidr_block
    }
  }

  listeners = {
    for key, port in local.udp_ports : key => {
      port     = port
      protocol = "UDP"
      forward  = { target_group_key = key }
    }
  }

  target_groups = {
    for key, port in local.udp_ports : key => {
      name                   = "${var.name}-${key}"
      protocol               = "UDP"
      port                   = port
      target_type            = "instance"
      create_attachment      = false # the Auto Scaling group registers its instances
      deregistration_delay   = 15
      connection_termination = true # on deploy, cut old flows so players move to the new instance

      health_check = {
        protocol            = "HTTP"
        port                = tostring(var.health_port)
        path                = "/healthz"
        interval            = 10
        healthy_threshold   = 2
        unhealthy_threshold = 2
      }
    }
  }
}
