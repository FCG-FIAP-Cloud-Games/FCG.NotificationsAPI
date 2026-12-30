# A role e seus vínculos pertencem ao chamador. Este módulo gerencia apenas
# o grupo da função definitiva, criado antes da Lambda.
resource "aws_cloudwatch_log_group" "notifications" {
  name              = "/aws/lambda/${var.function_name}"
  retention_in_days = 14
  tags              = merge(var.tags, { Environment = var.environment })
}

module "execution_iam" {
  source = "./iam"

  user_created_queue_arn      = var.user_created_queue_arn
  payment_processed_queue_arn = var.payment_processed_queue_arn
  log_group_arn               = aws_cloudwatch_log_group.notifications.arn
}
