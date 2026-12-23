# Notifications Lambda — LAM-06 e LAM-07

Módulo filho que declara a função e dois gatilhos SQS desabilitados. O projeto raiz fornece o provider AWS, as tags padrão, a conta, a região e o backend. Nenhuma leitura de state remoto é necessária neste módulo. A ligação com o ambiente compartilhado depende da decisão do grupo sobre o repositório definitivo.

## Gerar o pacote

Na raiz de FCG.NotificationsAPI, com PowerShell 7.4 ou superior e SDK compatível com net8.0, execute:

```powershell
pwsh -NoProfile -File ./scripts/package-lambda.ps1
```

O script faz restore implícito e publica em Release. Use `-NoRestore` somente após restaurar o projeto com as mesmas dependências. Em caso de erro, interrompa a pipeline e não use um ZIP de uma execução anterior.

O artefato local é `artifacts/notifications-lambda/FCG.Notifications.Lambda.zip`. A ordem das entradas e os timestamps do ZIP são estáveis. Para comparar hashes entre ambientes, mantenha as mesmas versões de SDK, PowerShell, dependências e fontes. O script verifica as DLLs de runtime do manifesto, o framework e o handler do assembly extraído. Não executa a Lambda.

## Integração futura

Passe o ZIP ao executor do Terraform antes do plan e mantenha o mesmo arquivo até a implantação. Forneça o caminho absoluto em `package_path`. O módulo calcula `filebase64sha256` diretamente do ZIP. O SHA-256 exibido pelo script está em hexadecimal.

| Entrada | Origem |
| --- | --- |
| function_name | Nome completo, sugerido `<messaging.prefix>-notifications` |
| environment | `messaging.environment` (lab ou shared) |
| tags | Tags adicionais opcionais. Environment vem do parâmetro environment |
| execution_role_arn | Role da Lambda fornecida pela Infra, com confiança e permissões verificadas pelo responsável |
| user_created_queue_arn | `messaging.queues["notifications-user-created"].arn` |
| payment_processed_queue_arn | `messaging.queues["notifications-payment-processed"].arn` |
| memory_size / timeout | 256 MB e 5 segundos até a revisão na LAM-09 |

Na mesma configuração Terraform, passe as referências das filas diretamente. Entre repositórios, forneça o artefato e os valores do output messaging do ambiente correto. Verifique conta e região no chamador. Versione a referência do módulo ao integrá-lo e mantenha o lock do provider no projeto raiz.

A função expõe `function_name`, `function_arn` e `source_code_hash`.

## Gatilhos SQS da LAM-07

Os dois mappings apontam para `aws_lambda_function.notifications.arn`. Cada um recebe o mesmo ARN usado pela variável de ambiente que o roteador consulta. Os UUIDs estarão disponíveis após o provisionamento.

| Entrada do módulo | Variável da função | Saída do mapping |
| --- | --- | --- |
| `user_created_queue_arn` | `Sqs__UserCreatedQueueArn` | `user_created_mapping_uuid` |
| `payment_processed_queue_arn` | `Sqs__PaymentProcessedQueueArn` | `payment_processed_mapping_uuid` |

Ambos têm `enabled = false` explícito. Até a LAM-09, cada lote contém no máximo uma mensagem e a janela de agrupamento é zero. Isso limita o impacto de uma falha por lote. Não limita a concorrência entre invocações.

### Antes da ativação

1. Integrar e testar os dois processadores reais, inclusive a idempotência em reentregas. Confirmar suporte ao runtime escolhido.
2. Antes mesmo de criar os mappings, validar a role de execução da Lambda, a confiança e as permissões de consumo das duas filas e de gravação de logs. O módulo não cria políticas IAM.
3. Conferir os ARNs das filas principais do ambiente e a região da função. Na LAM-09, revisar a visibilidade das filas com a recomendação de pelo menos seis vezes o timeout da função mais a janela de agrupamento. Os valores atuais de referência são 30 s de visibilidade, 5 s de timeout e 0 s de janela.
4. Na LAM-10, testar o retorno por MessageId e configurar `ReportBatchItemFailures` nos dois mappings em conjunto com o handler. A LAM-07 não habilita respostas parciais.
5. Verificar `messaging.probeEnabled` e `messaging.probeQueue`. Confirmar que o mapping da QueueProbe para pagamentos está desativado e sem processamento pendente. Dois consumidores nessa mesma fila disputam mensagens e a prova pode confirmar pagamentos sem emitir a notificação.

## Validar sem backend

Execute na raiz de FCG.NotificationsAPI com Terraform 1.11 ou superior da série 1.x. A inicialização requer o provider hashicorp/aws compatível com ~> 6.75.0 em cache ou acesso ao registry.

```powershell
$module = 'terraform/modules/notifications-lambda'
$check = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $check | Out-Null
Copy-Item -Path "$module/*.tf" -Destination $check
$lock = git -C ../FCG-FIAP-Repo-Infra show origin/develop:terraform/environments/dev/.terraform.lock.hcl
if ($LASTEXITCODE -or !($lock -match 'version\s+= "6\.75\.0"')) { throw 'Confira o lock da Infra para AWS 6.75.0.' }
$lock | Set-Content -LiteralPath "$check/.terraform.lock.hcl" -Encoding ascii
terraform "-chdir=$check" fmt -check
if ($LASTEXITCODE) { throw 'Falha no fmt' }
terraform "-chdir=$check" init -backend=false -input=false -lockfile=readonly
if ($LASTEXITCODE) { throw 'Falha no init' }
terraform "-chdir=$check" validate
if ($LASTEXITCODE) { throw 'Falha no validate' }
```
