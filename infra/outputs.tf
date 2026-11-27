output "rendezvous_host" {
  description = "Put this in NetworkConfig.rendezvousHost (or pass -rendezvous <host>) in the game."
  value       = module.nlb.dns_name
}

output "region" {
  value = var.region
}

output "releases_bucket" {
  value = module.releases.s3_bucket_id
}

output "release_parameter" {
  value = aws_ssm_parameter.release.name
}

output "autoscaling_group" {
  value = module.asg.autoscaling_group_name
}

output "log_group" {
  value = aws_cloudwatch_log_group.server.name
}

output "deploy_role_arn" {
  description = "For the GitHub Actions variable AWS_DEPLOY_ROLE_ARN (null when github_repository is empty)."
  value       = local.github_enabled ? module.deploy_role.arn : null
}
