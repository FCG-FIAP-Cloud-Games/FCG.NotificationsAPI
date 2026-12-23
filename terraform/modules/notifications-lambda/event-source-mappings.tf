# LAM-07: manter ambos desabilitados até cumprir os requisitos de ativação do README.
resource "aws_lambda_event_source_mapping" "user_created" {
  event_source_arn                   = var.user_created_queue_arn
  function_name                      = aws_lambda_function.notifications.arn
  enabled                            = false
  batch_size                         = 1
  maximum_batching_window_in_seconds = 0
}

resource "aws_lambda_event_source_mapping" "payment_processed" {
  event_source_arn                   = var.payment_processed_queue_arn
  function_name                      = aws_lambda_function.notifications.arn
  enabled                            = false
  batch_size                         = 1
  maximum_batching_window_in_seconds = 0
}
