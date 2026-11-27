# The server's log (including the clients' REPORT lines: NAT type, direct/relayed per peer)
# is shipped to CloudWatch Logs by the CloudWatch agent - the data for the evaluation chapter.

resource "aws_cloudwatch_log_group" "server" {
  name              = "/${var.name}/server"
  retention_in_days = 90
}

resource "aws_ssm_parameter" "cw_agent_config" {
  # The "AmazonCloudWatch-" prefix lets the managed CloudWatchAgentServerPolicy read it.
  name = "AmazonCloudWatch-${var.name}"
  type = "String"
  value = templatefile("${path.module}/templates/cloudwatch-agent.json.tftpl", {
    log_group = aws_cloudwatch_log_group.server.name
  })
}
