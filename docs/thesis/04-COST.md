# 4. Cost (eu-central-1, USD, November 2026)

The stack is **applied for a test session or the defense and destroyed afterwards**, so the
relevant figure is the hourly price.

## 4.1 Hourly cost while applied

| Item | ≈ per hour | Notes |
|---|---|---|
| Network Load Balancer | $0.027 | + ≈ $0.006 per NLCU-hour; a few players use well under 1 NLCU |
| Public IPv4: 2 NLB nodes + 1 instance | $0.015 | $0.005 each per hour |
| EC2 `t4g.small` (Graviton) | ≈ $0.019 | Two instances briefly during a deploy |
| EBS gp3 8 GiB | ≈ $0.001 | |
| CloudWatch Logs, S3, SSM Parameter Store | ≈ $0 | Negligible at this volume |
| **Total** | **≈ $0.07 / hour** | |

| Session | ≈ cost |
|---|---|
| One test evening (4 h) | $0.28 |
| Defense day (12 h) | $0.80 |
| Accidentally left on for a month | ≈ $50. Always run `terraform destroy` |

The verification deploy on 2026-11-27 (apply, deploy, tests, destroy; about 30 minutes) cost a few cents.

## 4.2 Bandwidth

Relay egress per relayed player at 30 Hz is ≈ 30 × (128 + 328) B/s ≈ **49 MB/h**, assuming:
- 100-byte inputs and 300-byte snapshots;
- 28 B of IP/UDP headers on each packet.

A 4-player game with every pair relayed is ≈ 0.15 GB/h. That's about $0.01/h for data transfer out.
Directly connected pairs cost nothing: their traffic never touches AWS.

## 4.3 What the optional hardening would add (§3.6)

| Upgrade | ≈ extra per hour |
|---|---|
| 4 interface VPC endpoints × 2 AZs | $0.096 (more than the whole stack) |
| Customer-managed KMS key | $0.0014 |
| Alarms, dashboard, flow logs | ≈ $0.01 |

## 4.4 Price sources
These are approximate Frankfurt list prices. **Check the AWS Pricing Calculator before quoting them.**
- ELB: https://aws.amazon.com/elasticloadbalancing/pricing/
- EC2: https://aws.amazon.com/ec2/pricing/on-demand/
- Public IPv4: https://aws.amazon.com/vpc/pricing/
- PrivateLink / VPC endpoints: https://aws.amazon.com/privatelink/pricing/
- CloudWatch: https://aws.amazon.com/cloudwatch/pricing/
