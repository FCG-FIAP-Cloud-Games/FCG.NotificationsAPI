output "function_name" {
  value = aws_lambda_function.notifications.function_name
}

output "function_arn" {
  value = aws_lambda_function.notifications.arn
}

output "source_code_hash" {
  value = aws_lambda_function.notifications.source_code_hash
}

output "user_created_mapping_uuid" {
  value = aws_lambda_event_source_mapping.user_created.uuid
}

output "payment_processed_mapping_uuid" {
  value = aws_lambda_event_source_mapping.payment_processed.uuid
}

output "trust_policy_json" {
  description = "Documento de confiança para o proprietário da role externa."
  value       = module.execution_iam.trust_policy_json
}

output "execution_policy_json" {
  description = "Permissões mínimas a vincular à role externa antes de criar os mappings."
  value       = module.execution_iam.execution_policy_json
}

output "log_group_arn" {
  value = aws_cloudwatch_log_group.notifications.arn
}
