# Notifications Lambda - LAM-06 a LAM-10

Módulo filho que declara a função, seu grupo de logs e dois gatilhos SQS desabilitados. A role de execução e os vínculos IAM continuam externos. O projeto raiz fornece o provider AWS, as tags padrão, a conta, a região e o backend. Nenhuma leitura de state remoto é necessária neste módulo. A ligação com o ambiente compartilhado depende da decisão do grupo sobre o repositório definitivo.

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
| user_created_visibility_timeout_seconds | Visibilidade da fila de cadastro, obrigatória |
| payment_processed_visibility_timeout_seconds | Visibilidade da fila de pagamento, obrigatória |

Na mesma configuração Terraform, passe as referências das filas diretamente. Entre repositórios, forneça o artefato e os valores do output messaging do ambiente correto. Verifique conta e região no chamador. Versione a referência do módulo ao integrá-lo e mantenha o lock do provider no projeto raiz.

A função expõe `function_name`, `function_arn` e `source_code_hash`.

## Gatilhos SQS da LAM-07

Os dois mappings apontam para `aws_lambda_function.notifications.arn`. Cada um recebe o mesmo ARN usado pela variável de ambiente que o roteador consulta. Os UUIDs estarão disponíveis após o provisionamento.

| Entrada do módulo | Variável da função | Saída do mapping |
| --- | --- | --- |
| `user_created_queue_arn` | `Sqs__UserCreatedQueueArn` | `user_created_mapping_uuid` |
| `payment_processed_queue_arn` | `Sqs__PaymentProcessedQueueArn` | `payment_processed_mapping_uuid` |

Ambos têm `enabled = false` explícito. Os limites da LAM-09 só controlam o consumo após a ativação.

### Antes da ativação

1. Integrar e testar os dois processadores reais, inclusive a idempotência em reentregas. Confirmar suporte ao runtime escolhido.
2. Antes mesmo de criar os mappings, validar a role de execução da Lambda, a confiança e as permissões de consumo das duas filas e de gravação de logs. Consulte o contrato da LAM-08 abaixo.
3. Conferir os ARNs das filas principais, a região, as duas visibilidades informadas e a cota regional disponível para a reserva.
4. Antes de ativar o consumo, confirme que os dois mappings implantados têm `ReportBatchItemFailures` e que o pacote contém o handler da LAM-10. Sem essa opção, uma resposta normal com falhas individuais pode confirmar todo o lote.
5. Verificar `messaging.probeEnabled` e `messaging.probeQueue`. Confirmar que o mapping da QueueProbe para pagamentos está desativado e sem processamento pendente. Dois consumidores nessa mesma fila disputam mensagens e a prova pode confirmar pagamentos sem emitir a notificação.

## LAM-08 — contrato da role externa

O módulo recebe `execution_role_arn` e não altera a role ou seus vínculos. A Infra de referência usa `runtime_roles` para roles preexistentes. A política genérica de Notifications inclui `sqs:ChangeMessageVisibility`. Não a acumule com a política mínima. Não reutilize a role da QueueProbe nem a identidade de provisionamento.

| Documento ou saída | Uso |
| --- | --- |
| `trust_policy_json` | O proprietário da role usa o JSON em `assume_role_policy`. Apenas `lambda.amazonaws.com` pode executar `sts:AssumeRole`. |
| `execution_policy_json` | O proprietário vincula o JSON à role dedicada. Permite somente as cinco ações abaixo. |
| `log_group_arn` | ARN do grupo declarado para a função definitiva. |

- **Filas** — `sqs:ReceiveMessage`, `sqs:DeleteMessage` e `sqs:GetQueueAttributes` apenas nos dois ARNs de entrada dos mappings. Os nomes devem terminar em `notifications-user-created` e `notifications-payment-processed`, com o mesmo prefixo, região e conta. Não inclua URLs, DLQs ou a fila do catálogo.
- **Logs** — `logs:CreateLogStream` e `logs:PutLogEvents` apenas em `<ARN do grupo>:log-stream:*`. O curinga abrange os streams dinâmicos de uma única função. O Terraform declara `/aws/lambda/<function_name>` antes da função, com retenção de 14 dias. A identidade de provisionamento precisa gerenciar esse grupo. A role da Lambda não recebe `logs:CreateLogGroup`.
- **Criptografia** — as filas da Infra usam SSE-SQS. Não há permissão KMS. Se a Infra migrar para SSE-KMS, reavaliar a chave e sua política antes de consumir.

### Ordem de integração

1. Confirme o nome da função, a conta e a região, os dois ARNs do output `messaging` e a propriedade do grupo. Se o nome do grupo já estiver sob controle de outro state, interrompa a integração e alinhe o uso do grupo externo. Não há importação nem adoção automática.
2. Para configurar a role antes da Lambda, o responsável por IAM pode consumir diretamente o submódulo `notifications-lambda/iam` na mesma revisão. Ele gera apenas documentos e recebe `user_created_queue_arn`, `payment_processed_queue_arn` e `log_group_arn`. Use o ARN esperado `arn:<partição>:logs:<região>:<conta>:log-group:/aws/lambda/<function_name>` sem curinga. Isso evita depender de saídas de uma função ainda não criada.
3. Configure a confiança e vincule a política de execução na origem da role. Confirme que não há outras políticas ampliando o acesso e aguarde a propagação das permissões. A identidade que provisiona a função precisa poder passar essa role ao Lambda.
4. Forneça o ARN da role pronta em `execution_role_arn`. Se estiver no mesmo grafo, o chamador deve fazer o módulo depender também da conclusão do vínculo da política. Entre states, ordene as etapas na pipeline. Apenas receber o ARN da role não garante que as permissões já estejam associadas.
5. Confira os documentos expostos pelo módulo e as permissões efetivas antes de ativar os gatilhos. Ambos continuam desabilitados. A validação local não consulta a conta AWS nem verifica vínculos externos.

Referências da AWS: [confiança da role](https://docs.aws.amazon.com/lambda/latest/dg/lambda-intro-execution-role.html), [ações para SQS](https://docs.aws.amazon.com/aws-managed-policy/latest/reference/AWSLambdaSQSQueueExecutionRole.html), [recursos de logs](https://docs.aws.amazon.com/service-authorization/latest/reference/list_logs.html) e [SSE-SQS](https://docs.aws.amazon.com/AWSSimpleQueueService/latest/SQSDeveloperGuide/sqs-configure-sqs-sse-queue.html).

## LAM-09 - limites operacionais

Os padrões são hipóteses de laboratório. Todos os valores são inteiros.

| Entrada | Padrão | Limite do módulo |
| --- | ---: | --- |
| `memory_size` | 256 MB | 128 a 10240 MB |
| `timeout` | 5 s | 1 a 900 s, mantendo o teto conservador do módulo |
| `batch_size` | 1 | 1 a 10000 mensagens por lote Standard |
| `maximum_batching_window_in_seconds` | 0 s | 0 a 300 s, mínimo de 1 s para lotes acima de 10 |
| `user_created_maximum_concurrency` | 2 | 2 a 1000 invocações simultâneas |
| `payment_processed_maximum_concurrency` | 2 | 2 a 1000 invocações simultâneas |
| `reserved_concurrent_executions` | 5 | Pelo menos a soma dos dois limites |

O lote e a janela são comuns aos dois mappings. Cada invocação processa as mensagens sequencialmente e compartilha o timeout entre elas. O lote inicial permanece unitário. Após integrar os processadores reais, meça a duração do lote, o consumo de memória, as reentregas e a capacidade dos serviços dependentes antes de aumentar o lote ou a concorrência.

Cada fila pode originar até duas invocações simultâneas com os padrões. Juntas chegam a quatro, deixando uma unidade da reserva fora do alcance dos mappings. A reserva limita a função e reduz a capacidade disponível para outras funções mesmo com os gatilhos desabilitados. Antes do provisionamento, confirme que a conta comporta a reserva e mantém 100 unidades sem reserva na região.

O chamador deve fornecer a visibilidade de cada fila principal. Na referência da Infra, `terraform/environments/dev/messaging.tf` define 30 s para ambas e o output `messaging.queues` não expõe esse atributo. Passe os valores confirmados pelo responsável pelas filas e atualize-os se a Infra mudar. O módulo não consulta a AWS nem detecta divergência entre o valor informado e o efetivo.

```hcl
user_created_visibility_timeout_seconds      = 30
payment_processed_visibility_timeout_seconds = 30
```

Para cada fila o módulo exige `6 × timeout + janela ≤ visibilidade ≤ 43200` em segundos. Com 5 s e janela zero, o mínimo é exatamente 30 s. Uma janela de 1 s exige pelo menos 31 s nas duas filas se o timeout permanecer em 5 s. O chamador deve ajustar os parâmetros em conjunto.

Consulte a documentação AWS sobre [lotes e visibilidade](https://docs.aws.amazon.com/lambda/latest/dg/services-sqs-configure.html), [concorrência por fila](https://docs.aws.amazon.com/lambda/latest/dg/services-sqs-scaling.html) e [reserva da função](https://docs.aws.amazon.com/lambda/latest/dg/configuration-concurrency.html).

## LAM-10 - respostas parciais

Os dois mappings Standard continuam desabilitados. Quando ativos, usam [respostas parciais do SQS](https://docs.aws.amazon.com/lambda/latest/dg/services-sqs-errorhandling.html). O handler valida todos os identificadores antes do primeiro escopo. Um registro nulo, um MessageId ausente, com espaços ou repetido, ou uma falha na inicialização da raiz invalida a invocação inteira.

Falhas no corpo, roteamento, resolução, processamento ou descarte assíncrono entram em `batchItemFailures` pelo MessageId do SQS. Os registros seguintes continuam em ordem. Cancelamento interrompe o lote e inclui o registro corrente e os restantes. Com 500 ms ou menos antes de iniciar outro registro, o handler devolve os pendentes. A margem é provisória e não interrompe trabalho já iniciado.

Um timeout fatal impede a resposta parcial e pode causar reentrega do lote inteiro. O descarte também pode falhar depois de um efeito externo. Os processadores precisam tolerar reentregas. Monitore as contagens de falhas mesmo em invocações concluídas normalmente.

## Validar sem backend

Execute na raiz de FCG.NotificationsAPI com Terraform 1.11 ou superior da série 1.x. A inicialização requer o provider hashicorp/aws compatível com ~> 6.75.0 em cache ou acesso ao registry.

```powershell
$module = 'terraform/modules/notifications-lambda'
$check = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $check | Out-Null
Copy-Item -Path "$module/*.tf" -Destination $check
Copy-Item -Path "$module/iam" -Destination "$check/iam" -Recurse
Copy-Item -Path "$module/tests" -Destination "$check/tests" -Recurse
$lock = git -C ../FCG-FIAP-Repo-Infra show origin/develop:terraform/environments/dev/.terraform.lock.hcl
if ($LASTEXITCODE -or !($lock -match 'version\s+= "6\.75\.0"')) { throw 'Confira o lock da Infra para AWS 6.75.0.' }
$lock | Set-Content -LiteralPath "$check/.terraform.lock.hcl" -Encoding ascii
terraform "-chdir=$check" fmt -recursive -check
if ($LASTEXITCODE) { throw 'Falha no fmt' }
terraform "-chdir=$check" init -backend=false -input=false -lockfile=readonly
if ($LASTEXITCODE) { throw 'Falha no init' }
terraform "-chdir=$check" validate
if ($LASTEXITCODE) { throw 'Falha no validate' }
terraform "-chdir=$check" test
if ($LASTEXITCODE) { throw 'Falha nos testes simulados' }
```

Os testes usam `mock_provider "aws"` e somente `command = plan`. O arquivo local `main.tf` fornece bytes para o cálculo do hash nos testes, sem exigir um ZIP nem validar o pacote real.
