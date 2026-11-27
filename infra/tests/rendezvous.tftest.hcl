# Offline tests: the AWS provider is mocked, nothing is created and no credentials are needed.
# Run with:  terraform -chdir=infra init && terraform -chdir=infra test
#
# The resources live inside community modules, so the assertions use the modules' outputs
# (and the rendered user data). What the modules do internally is their own tested contract.

mock_provider "aws" {
  mock_data "aws_availability_zones" {
    defaults = { names = ["eu-central-1a", "eu-central-1b", "eu-central-1c"] }
  }
  mock_data "aws_ssm_parameter" {
    defaults = { insecure_value = "ami-0123456789abcdef0", value = "ami-0123456789abcdef0" }
  }
  mock_data "aws_caller_identity" {
    defaults = { account_id = "123456789012" }
  }
  mock_data "aws_partition" {
    defaults = { partition = "aws", dns_suffix = "amazonaws.com" }
  }
  mock_data "aws_iam_policy_document" {
    defaults = { json = "{\"Version\":\"2012-10-17\",\"Statement\":[]}" }
  }

  # The provider validates ARN arguments even when mocked, so give the resources whose ARNs
  # feed other resources well-formed ones.
  mock_resource "aws_lb" {
    defaults = { arn = "arn:aws:elasticloadbalancing:eu-central-1:123456789012:loadbalancer/net/rendezvous/0123456789abcdef" }
  }
  mock_resource "aws_lb_target_group" {
    defaults = { arn = "arn:aws:elasticloadbalancing:eu-central-1:123456789012:targetgroup/rendezvous/0123456789abcdef" }
  }
  mock_resource "aws_iam_instance_profile" {
    defaults = { arn = "arn:aws:iam::123456789012:instance-profile/rendezvous-instance" }
  }
  mock_resource "aws_iam_openid_connect_provider" {
    defaults = { arn = "arn:aws:iam::123456789012:oidc-provider/token.actions.githubusercontent.com" }
  }
  mock_resource "aws_autoscaling_group" {
    defaults = { arn = "arn:aws:autoscaling:eu-central-1:123456789012:autoScalingGroup:uuid:autoScalingGroupName/rendezvous" }
  }
  mock_resource "aws_s3_bucket" {
    defaults = { arn = "arn:aws:s3:::rendezvous-releases-123456789012", id = "rendezvous-releases-123456789012" }
  }
  mock_resource "aws_ssm_parameter" {
    defaults = { arn = "arn:aws:ssm:eu-central-1:123456789012:parameter/rendezvous/release" }
  }
  mock_resource "aws_launch_template" {
    defaults = { id = "lt-0123456789abcdef0", latest_version = 1 }
  }
  mock_resource "aws_iam_role" {
    defaults = { arn = "arn:aws:iam::123456789012:role/rendezvous" }
  }
  mock_resource "aws_iam_policy" {
    defaults = { arn = "arn:aws:iam::123456789012:policy/rendezvous" }
  }
  mock_resource "aws_security_group" {
    defaults = { id = "sg-0123456789abcdef0" }
  }
  mock_resource "aws_vpc" {
    defaults = { id = "vpc-0123456789abcdef0", cidr_block = "10.40.0.0/24" }
  }
  mock_resource "aws_subnet" {
    defaults = { id = "subnet-0123456789abcdef0" }
  }
}

run "load_balancer_exposes_both_udp_ports_with_http_health_checks" {
  command = apply

  assert {
    condition     = toset([for l in module.nlb.listeners : "${l.protocol}:${l.port}"]) == toset(["UDP:7000", "UDP:7001"])
    error_message = "Expected UDP listeners on 7000 (rendezvous/relay) and 7001 (NAT probe)."
  }
  assert {
    condition = alltrue([for tg in module.nlb.target_groups :
      tg.protocol == "UDP" && tg.health_check[0].protocol == "HTTP" && tg.health_check[0].path == "/healthz" && tg.health_check[0].port == "8081"
    ])
    error_message = "Target groups must be UDP, health-checked over HTTP :8081/healthz."
  }
  assert {
    condition     = length(module.vpc.public_subnets) == 2
    error_message = "The load balancer must span two AZs."
  }
}

run "autoscaling_group_heals_on_app_failure_and_starts_empty" {
  command = apply

  assert {
    condition     = module.asg.autoscaling_group_health_check_type == "ELB"
    error_message = "The group must act on load balancer health, not just EC2 status."
  }
  assert {
    condition     = module.asg.autoscaling_group_min_size == 0 && module.asg.autoscaling_group_max_size == 2 && module.asg.autoscaling_group_desired_capacity == 0
    error_message = "Start empty (first deploy scales to 1) with room for one extra instance during deploys."
  }
}

run "user_data_boots_the_pinned_release_in_the_sandboxed_service" {
  command = apply

  assert {
    condition = alltrue([
      strcontains(local.user_data, "--name \"/rendezvous/release\""),
      strcontains(local.user_data, "s3://rendezvous-releases-123456789012/releases/"),
      strcontains(local.user_data, "Environment=RDV_PORT=7000"),
      strcontains(local.user_data, "Environment=RDV_HEALTH_PORT=8081"),
      strcontains(local.user_data, "DynamicUser=yes"),
    ])
    error_message = "User data must read the release pointer and start the sandboxed service with the right ports."
  }
}

run "no_ci_role_without_a_repository" {
  command = apply

  assert {
    condition     = output.deploy_role_arn == null && module.github_oidc.arn == null
    error_message = "Without github_repository nothing CI-related may be created."
  }
}

run "ci_role_exists_with_a_repository" {
  command = apply

  variables {
    github_repository = "NorksX/ds-p2p-cs2d"
  }

  assert {
    condition     = output.deploy_role_arn != null && module.github_oidc.arn != null
    error_message = "With a repository, the OIDC provider and deploy role must exist."
  }
}

run "game_port_is_configurable" {
  command = apply

  variables {
    game_port = 9000
  }

  assert {
    condition     = toset([for l in module.nlb.listeners : l.port]) == toset([9000, 9001])
    error_message = "Listeners must follow game_port and game_port + 1."
  }
}

run "rejects_non_graviton_instance_types" {
  command = plan

  variables {
    instance_type = "t3.small"
  }

  expect_failures = [var.instance_type]
}
