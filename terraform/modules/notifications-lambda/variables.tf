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
  description = "Memória em MB, provisória até a LAM-09."
  default     = 256
  validation {
    condition     = var.memory_size >= 128 && var.memory_size <= 10240 && floor(var.memory_size) == var.memory_size
    error_message = "A memória deve ser um inteiro entre 128 e 10240 MB."
  }
}

variable "timeout" {
  type        = number
  description = "Timeout em segundos, provisório até a LAM-09."
  default     = 5
  validation {
    condition     = var.timeout >= 1 && var.timeout <= 900 && floor(var.timeout) == var.timeout
    error_message = "O timeout deve ser um inteiro entre 1 e 900 segundos."
  }
}
