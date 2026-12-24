terraform {
  required_version = ">= 1.11, < 2.0"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.75.0"
    }
  }
}

resource "aws_lambda_function" "notifications" {
  function_name                  = var.function_name
  role                           = var.execution_role_arn
  runtime                        = "dotnet8"
  handler                        = "FCG.Notifications.Lambda::FCG.Notifications.Lambda.NotificationsFunction::FunctionHandler"
  architectures                  = ["x86_64"]
  filename                       = var.package_path
  source_code_hash               = filebase64sha256(var.package_path)
  memory_size                    = var.memory_size
  timeout                        = var.timeout
  reserved_concurrent_executions = var.reserved_concurrent_executions
  tags                           = merge(var.tags, { Environment = var.environment })

  environment {
    variables = {
      Sqs__UserCreatedQueueArn      = var.user_created_queue_arn
      Sqs__PaymentProcessedQueueArn = var.payment_processed_queue_arn
    }
  }

  depends_on = [aws_cloudwatch_log_group.notifications]

  lifecycle {
    precondition {
      condition     = var.user_created_queue_arn != var.payment_processed_queue_arn
      error_message = "As filas de cadastro e pagamento devem ser distintas."
    }
  }
}
