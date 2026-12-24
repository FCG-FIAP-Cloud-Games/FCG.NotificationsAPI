variable "function_name" {
  type        = string
  description = "Nome físico completo, incluindo o prefixo do ambiente."
  validation {
    condition     = can(regex("^[a-zA-Z0-9_-]{1,64}$", var.function_name))
    error_message = "Informe um nome válido de até 64 caracteres."
  }
}

variable "environment" {
  type        = string
  description = "Ambiente definido pelo chamador da infraestrutura FCG."
  validation {
    condition     = contains(["lab", "shared"], var.environment)
    error_message = "Use lab ou shared."
  }
}

variable "tags" {
  type    = map(string)
  default = {}
}

variable "package_path" {
  type        = string
  description = "Caminho do ZIP gerado antes do planejamento, acessível ao Terraform."
}

variable "execution_role_arn" {
  type        = string
  description = "ARN de uma role de execução fornecida pelo chamador."
  validation {
    condition     = can(regex("^arn:aws[a-z0-9-]*:iam::[0-9]{12}:role/.+$", var.execution_role_arn))
    error_message = "Informe o ARN de uma role IAM."
  }
}

variable "user_created_queue_arn" {
  type        = string
  description = "ARN da fila notifications-user-created do output messaging."
  validation {
    condition     = can(regex("^arn:aws[a-z0-9-]*:sqs:[a-z0-9-]+:[0-9]{12}:[A-Za-z0-9_-]{1,80}$", var.user_created_queue_arn))
    error_message = "Informe o ARN da fila SQS Standard de cadastro."
  }
}

variable "payment_processed_queue_arn" {
  type        = string
  description = "ARN da fila notifications-payment-processed do output messaging."
  validation {
    condition     = can(regex("^arn:aws[a-z0-9-]*:sqs:[a-z0-9-]+:[0-9]{12}:[A-Za-z0-9_-]{1,80}$", var.payment_processed_queue_arn))
    error_message = "Informe o ARN da fila SQS Standard de pagamento."
  }
}

variable "memory_size" {
  type        = number
  description = "Memória da função em MB."
  nullable    = false
  default     = 256
  validation {
    condition     = var.memory_size >= 128 && var.memory_size <= 10240 && floor(var.memory_size) == var.memory_size
    error_message = "A memória deve ser um inteiro entre 128 e 10240 MB."
  }
}

variable "timeout" {
  type        = number
  description = "Tempo máximo de uma invocação em segundos, incluindo todo o lote."
  nullable    = false
  default     = 5
  validation {
    condition     = var.timeout >= 1 && var.timeout <= 900 && floor(var.timeout) == var.timeout
    error_message = "O timeout deve ser um inteiro entre 1 e 900 segundos."
  }
}

variable "batch_size" {
  type        = number
  description = "Máximo de mensagens por invocação nas duas filas Standard."
  default     = 1
  nullable    = false
  validation {
    condition     = floor(var.batch_size) == var.batch_size && var.batch_size >= 1 && var.batch_size <= 10000
    error_message = "O lote deve conter de 1 a 10000 mensagens, em número inteiro."
  }
  validation {
    condition     = var.batch_size <= 10 || var.maximum_batching_window_in_seconds >= 1
    error_message = "Lotes acima de 10 mensagens exigem janela de pelo menos 1 segundo."
  }
}

variable "maximum_batching_window_in_seconds" {
  type        = number
  description = "Janela de agrupamento em segundos para os dois mappings."
  default     = 0
  nullable    = false
  validation {
    condition = (
      floor(var.maximum_batching_window_in_seconds) == var.maximum_batching_window_in_seconds &&
      var.maximum_batching_window_in_seconds >= 0 && var.maximum_batching_window_in_seconds <= 300
    )
    error_message = "A janela deve ser um inteiro entre 0 e 300 segundos."
  }
}

variable "reserved_concurrent_executions" {
  type        = number
  description = "Concorrência reservada à função, sujeita à cota regional disponível."
  default     = 5
  nullable    = false
  validation {
    condition = (
      floor(var.reserved_concurrent_executions) == var.reserved_concurrent_executions &&
      var.reserved_concurrent_executions >= var.user_created_maximum_concurrency + var.payment_processed_maximum_concurrency
    )
    error_message = "A reserva deve ser inteira e cobrir a soma dos limites dos dois mappings."
  }
}

locals {
  minimum_visibility_seconds = 6 * var.timeout + var.maximum_batching_window_in_seconds
}

variable "user_created_maximum_concurrency" {
  type        = number
  description = "Limite de invocações simultâneas da fila de cadastro."
  default     = 2
  nullable    = false
  validation {
    condition = (
      floor(var.user_created_maximum_concurrency) == var.user_created_maximum_concurrency &&
      var.user_created_maximum_concurrency >= 2 && var.user_created_maximum_concurrency <= 1000
    )
    error_message = "A concorrência de cadastro deve ser um inteiro entre 2 e 1000."
  }
}

variable "user_created_visibility_timeout_seconds" {
  type        = number
  description = "Visibilidade efetiva em segundos da fila externa de cadastro."
  nullable    = false
  validation {
    condition = (
      floor(var.user_created_visibility_timeout_seconds) == var.user_created_visibility_timeout_seconds &&
      var.user_created_visibility_timeout_seconds >= local.minimum_visibility_seconds &&
      var.user_created_visibility_timeout_seconds <= 43200
    )
    error_message = "A visibilidade de cadastro deve ser inteira, de ${local.minimum_visibility_seconds} (6 × timeout + janela) a 43200 segundos."
  }
}

variable "payment_processed_maximum_concurrency" {
  type        = number
  description = "Limite de invocações simultâneas da fila de pagamento."
  default     = 2
  nullable    = false
  validation {
    condition = (
      floor(var.payment_processed_maximum_concurrency) == var.payment_processed_maximum_concurrency &&
      var.payment_processed_maximum_concurrency >= 2 && var.payment_processed_maximum_concurrency <= 1000
    )
    error_message = "A concorrência de pagamento deve ser um inteiro entre 2 e 1000."
  }
}

variable "payment_processed_visibility_timeout_seconds" {
  type        = number
  description = "Visibilidade efetiva em segundos da fila externa de pagamento."
  nullable    = false
  validation {
    condition = (
      floor(var.payment_processed_visibility_timeout_seconds) == var.payment_processed_visibility_timeout_seconds &&
      var.payment_processed_visibility_timeout_seconds >= local.minimum_visibility_seconds &&
      var.payment_processed_visibility_timeout_seconds <= 43200
    )
    error_message = "A visibilidade de pagamento deve ser inteira, de ${local.minimum_visibility_seconds} (6 × timeout + janela) a 43200 segundos."
  }
}
