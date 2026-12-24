# Módulo de documentos, sem recursos IAM ou dependência da role de execução.
terraform {
  required_version = ">= 1.11, < 2.0"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.75.0"
    }
  }
}

variable "user_created_queue_arn" {
  type = string
  validation {
    condition     = can(regex("^arn:aws[a-z0-9-]*:sqs:[a-z0-9-]+:[0-9]{12}:([A-Za-z0-9_-]+-)?notifications-user-created$", var.user_created_queue_arn))
    error_message = "Informe a fila principal de cadastro de Notifications."
  }
}

variable "payment_processed_queue_arn" {
  type = string
  validation {
    condition = var.payment_processed_queue_arn == format(
      "%snotifications-payment-processed",
      trimsuffix(var.user_created_queue_arn, "notifications-user-created")
    )
    error_message = "Use a fila de pagamentos de Notifications da mesma conta, região e ambiente do cadastro."
  }
}

variable "log_group_arn" {
  type = string
  validation {
    condition     = can(regex("^arn:aws[a-z0-9-]*:logs:[a-z0-9-]+:[0-9]{12}:log-group:/aws/lambda/[A-Za-z0-9_-]{1,64}$", var.log_group_arn))
    error_message = "Informe o ARN exato do grupo da função, sem sufixo de stream."
  }
}

data "aws_iam_policy_document" "trust" {
  statement {
    sid     = "LambdaAssumeRole"
    effect  = "Allow"
    actions = ["sts:AssumeRole"]

    principals {
      type        = "Service"
      identifiers = ["lambda.amazonaws.com"]
    }
  }
}

data "aws_iam_policy_document" "execution" {
  statement {
    sid    = "ConsumeNotifications"
    effect = "Allow"
    actions = [
      "sqs:ReceiveMessage",
      "sqs:DeleteMessage",
      "sqs:GetQueueAttributes",
    ]
    resources = [
      var.user_created_queue_arn,
      var.payment_processed_queue_arn,
    ]
  }

  statement {
    sid    = "WriteFunctionLogs"
    effect = "Allow"
    actions = [
      "logs:CreateLogStream",
      "logs:PutLogEvents",
    ]
    resources = ["${var.log_group_arn}:log-stream:*"]
  }
}

output "trust_policy_json" {
  value = data.aws_iam_policy_document.trust.json
}

output "execution_policy_json" {
  value = data.aws_iam_policy_document.execution.json
}
