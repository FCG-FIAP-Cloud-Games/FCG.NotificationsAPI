mock_provider "aws" {}

variables {
  function_name = "test-notifications"
  environment   = "lab"
  # Apenas uma entrada local para filebase64sha256. Não há deploy.
  package_path                                 = "main.tf"
  execution_role_arn                           = "arn:aws:iam::123456789012:role/test-notifications"
  user_created_queue_arn                       = "arn:aws:sqs:us-east-1:123456789012:test-notifications-user-created"
  payment_processed_queue_arn                  = "arn:aws:sqs:us-east-1:123456789012:test-notifications-payment-processed"
  user_created_visibility_timeout_seconds      = 30
  payment_processed_visibility_timeout_seconds = 30
}

run "respostas_parciais_sem_ativar_consumo" {
  command = plan
  variables {
    batch_size = 3
  }

  assert {
    condition = alltrue([
      for mapping in [
        aws_lambda_event_source_mapping.user_created,
        aws_lambda_event_source_mapping.payment_processed
      ] : mapping.enabled == false && mapping.batch_size == 3 &&
      one(mapping.function_response_types) == "ReportBatchItemFailures"
    ])
    error_message = "Ambos os mappings devem continuar desabilitados e aceitar respostas parciais."
  }
}

run "laboratorio" {
  command = plan
  assert {
    condition = (
      aws_lambda_function.notifications.memory_size == 256 &&
      aws_lambda_function.notifications.timeout == 5 &&
      aws_lambda_function.notifications.reserved_concurrent_executions == 5
    )
    error_message = "Limites incorretos na função."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.user_created.enabled == false &&
      aws_lambda_event_source_mapping.user_created.batch_size == 1 &&
      aws_lambda_event_source_mapping.user_created.maximum_batching_window_in_seconds == 0 &&
      aws_lambda_event_source_mapping.user_created.scaling_config[0].maximum_concurrency == 2
    )
    error_message = "Confira os limites e a desativação de user_created."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.payment_processed.enabled == false &&
      aws_lambda_event_source_mapping.payment_processed.batch_size == 1 &&
      aws_lambda_event_source_mapping.payment_processed.maximum_batching_window_in_seconds == 0 &&
      aws_lambda_event_source_mapping.payment_processed.scaling_config[0].maximum_concurrency == 2
    )
    error_message = "Confira os limites e a desativação de payment_processed."
  }
}

run "limites_personalizados" {
  command = plan
  variables {
    memory_size                                  = 10240
    timeout                                      = 900
    batch_size                                   = 10000
    maximum_batching_window_in_seconds           = 300
    user_created_visibility_timeout_seconds      = 5700
    payment_processed_visibility_timeout_seconds = 43200
    user_created_maximum_concurrency             = 3
    payment_processed_maximum_concurrency        = 4
    reserved_concurrent_executions               = 7
  }
  assert {
    condition = (
      aws_lambda_function.notifications.memory_size == 10240 &&
      aws_lambda_function.notifications.timeout == 900 &&
      aws_lambda_function.notifications.reserved_concurrent_executions == 7
    )
    error_message = "Limites incorretos na função."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.user_created.enabled == false &&
      aws_lambda_event_source_mapping.user_created.batch_size == 10000 &&
      aws_lambda_event_source_mapping.user_created.maximum_batching_window_in_seconds == 300 &&
      aws_lambda_event_source_mapping.user_created.scaling_config[0].maximum_concurrency == 3
    )
    error_message = "Confira os limites e a desativação de user_created."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.payment_processed.enabled == false &&
      aws_lambda_event_source_mapping.payment_processed.batch_size == 10000 &&
      aws_lambda_event_source_mapping.payment_processed.maximum_batching_window_in_seconds == 300 &&
      aws_lambda_event_source_mapping.payment_processed.scaling_config[0].maximum_concurrency == 4
    )
    error_message = "Confira os limites e a desativação de payment_processed."
  }
}

run "dez_sem_janela" {
  command = plan
  variables {
    batch_size                     = 10
    memory_size                    = 128
    timeout                        = 1
    reserved_concurrent_executions = 4
  }
  assert {
    condition = (
      aws_lambda_function.notifications.memory_size == 128 &&
      aws_lambda_function.notifications.timeout == 1 &&
      aws_lambda_function.notifications.reserved_concurrent_executions == 4
    )
    error_message = "Limites incorretos na função."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.user_created.enabled == false &&
      aws_lambda_event_source_mapping.user_created.batch_size == 10 &&
      aws_lambda_event_source_mapping.user_created.maximum_batching_window_in_seconds == 0 &&
      aws_lambda_event_source_mapping.user_created.scaling_config[0].maximum_concurrency == 2
    )
    error_message = "Confira os limites e a desativação de user_created."
  }

  assert {
    condition = (
      aws_lambda_event_source_mapping.payment_processed.enabled == false &&
      aws_lambda_event_source_mapping.payment_processed.batch_size == 10 &&
      aws_lambda_event_source_mapping.payment_processed.maximum_batching_window_in_seconds == 0 &&
      aws_lambda_event_source_mapping.payment_processed.scaling_config[0].maximum_concurrency == 2
    )
    error_message = "Confira os limites e a desativação de payment_processed."
  }
}

run "cadastro_insuficiente" {
  command = plan
  variables {
    user_created_visibility_timeout_seconds = 29
  }
  expect_failures = [var.user_created_visibility_timeout_seconds]
}

run "pagamento_insuficiente" {
  command = plan
  variables {
    payment_processed_visibility_timeout_seconds = 29
  }
  expect_failures = [var.payment_processed_visibility_timeout_seconds]
}

run "janela_exige_visibilidade" {
  command = plan
  variables {
    maximum_batching_window_in_seconds      = 1
    user_created_visibility_timeout_seconds = 31
  }
  expect_failures = [var.payment_processed_visibility_timeout_seconds]
}

run "timeout_excessivo" {
  command = plan
  variables {
    timeout = 6
  }
  expect_failures = [var.user_created_visibility_timeout_seconds, var.payment_processed_visibility_timeout_seconds]
}

run "reserva_insuficiente" {
  command = plan
  variables {
    payment_processed_maximum_concurrency = 4
  }
  expect_failures = [var.reserved_concurrent_executions]
}

run "reserva_fracionaria" {
  command = plan
  variables {
    reserved_concurrent_executions = 5.5
  }
  expect_failures = [var.reserved_concurrent_executions]
}

run "concorrencia_invalida" {
  command = plan
  variables {
    user_created_maximum_concurrency      = 1
    payment_processed_maximum_concurrency = 1001
    reserved_concurrent_executions        = 1002
  }
  expect_failures = [var.user_created_maximum_concurrency, var.payment_processed_maximum_concurrency]
}

run "lote_sem_janela" {
  command = plan
  variables {
    batch_size = 11
  }
  expect_failures = [var.batch_size]
}

run "lote_excessivo" {
  command = plan
  variables {
    batch_size                                   = 10001
    maximum_batching_window_in_seconds           = 1
    payment_processed_visibility_timeout_seconds = 31
    user_created_visibility_timeout_seconds      = 31
  }
  expect_failures = [var.batch_size]
}

run "janela_excessiva" {
  command = plan
  variables {
    maximum_batching_window_in_seconds           = 301
    payment_processed_visibility_timeout_seconds = 331
    user_created_visibility_timeout_seconds      = 331
  }
  expect_failures = [var.maximum_batching_window_in_seconds]
}

run "visibilidade_invalida" {
  command = plan
  variables {
    user_created_visibility_timeout_seconds      = 43201
    payment_processed_visibility_timeout_seconds = 30.5
  }
  expect_failures = [var.user_created_visibility_timeout_seconds, var.payment_processed_visibility_timeout_seconds]
}

run "limites_da_funcao" {
  command = plan
  variables {
    memory_size                                  = 127
    timeout                                      = 901
    payment_processed_visibility_timeout_seconds = 6000
    user_created_visibility_timeout_seconds      = 6000
  }
  expect_failures = [var.memory_size, var.timeout]
}
