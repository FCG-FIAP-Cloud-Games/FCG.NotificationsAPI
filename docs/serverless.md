# Notifications Serverless — EP02-01, issue #91

**Estado em 23/12/2026.** A fundação independente está implementada e testada localmente. Os processadores reais ainda não estão registrados. Os dois mappings estão desabilitados na definição Terraform. Não há implantação AWS comprovada. O [fluxo da Fase 2](../README.md) continua disponível com RabbitMQ, MassTransit, PostgreSQL e SMTP.

## Caminho de uma mensagem

O desenho mostra a ligação prevista pelo Terraform. Cada mapping entrega lotes de uma única fila. O redrive pertence ao SQS. As linhas pontilhadas indicam operações condicionais ou integrações pendentes.

```mermaid
flowchart TD
    U["SQS de cadastro"] --> MU["Mapping de cadastro desabilitado"]
    P["SQS de pagamento"] --> MP["Mapping de pagamento desabilitado"]
    U -.->|Redrive| DU["DLQ de cadastro"]
    P -.->|Redrive| DP["DLQ de pagamento"]
    MU --> H["NotificationsFunction"]
    MP --> H
    H --> S["Escopo DI por mensagem"]
    S --> R["SqsEventRouter por ARN"]
    R --> D["EventDeserializer v1"]
    D -.-> A["Processador tipado pendente"]
    A -.-> B["Resposta parcial por MessageId"]
    H -->|Falhas individuais| B
    H --> L["Contagens no log da invocação"]
```

### Componentes e responsabilidades

| Arquivo | Responsabilidade |
| --- | --- |
| [Projeto Lambda](../src/FCG.Notifications.Lambda/FCG.Notifications.Lambda.csproj) | Reutiliza Application e o gerenciamento central de pacotes. Não inicia ASP.NET Core, RabbitMQ, serviços hospedados, PostgreSQL ou SMTP. |
| [NotificationsFunction.cs](../src/FCG.Notifications.Lambda/NotificationsFunction.cs) | `FunctionHandler(SQSEvent, ILambdaContext)` delega a `ProcessBatchAsync`. O `DefaultLambdaJsonSerializer` lê o envelope e grava a resposta. |
| [LambdaBootstrap.cs](../src/FCG.Notifications.Lambda/Bootstrap/LambdaBootstrap.cs) | O composition root usa `Lazy<ServiceProvider>` para reutilizar a raiz no mesmo ambiente de execução. Valida a construção e os escopos. Registra as opções como singleton e o roteador e o delegate como scoped. |
| [SqsOptions.cs](../src/FCG.Notifications.Lambda/Configuration/SqsOptions.cs) | Lê duas variáveis de ambiente. Valida formato e distinção dos ARNs. O roteador exige ambos. |
| [SqsRecordHandler.cs](../src/FCG.Notifications.Lambda/Messaging/SqsRecordHandler.cs) e [SqsEventRouter.cs](../src/FCG.Notifications.Lambda/Messaging/SqsEventRouter.cs) | Comparam `EventSourceArn` integralmente, com distinção de maiúsculas. O corpo não determina a rota. |
| [EventDeserializer.cs](../src/FCG.Notifications.Lambda/Messaging/EventDeserializer.cs) | Lê o JSON bruto do `Body` uma vez, rejeita campos duplicados mesmo com capitalização diferente e aplica as validações dos contratos. Para SNS, exige entrega bruta sem envelope de notificação. |

### Contratos e configuração externa

| Fila principal | Entrada do módulo → variável da função | Contrato e campos específicos |
| --- | --- | --- |
| `notifications-user-created` | `user_created_queue_arn` → `Sqs__UserCreatedQueueArn` | [UserCreatedEvent](../src/FCG.Notifications.Application/Messaging/Contracts/UserCreatedEvent.cs) com `Name` e `Email` |
| `notifications-payment-processed` | `payment_processed_queue_arn` → `Sqs__PaymentProcessedQueueArn` | [PaymentProcessedEvent](../src/FCG.Notifications.Application/Messaging/Contracts/PaymentProcessedEvent.cs) com `PaymentId`, `OrderId`, `GameId`, `Amount`, `Currency` e `Status` |

Ambos carregam `EventId`, `CorrelationId`, `OccurredAt`, `Version` igual a 1 e `UserId`. São aceitos nomes em camelCase ou PascalCase. Os valores preservam GUIDs, datas com deslocamento e precisão decimal. O status deve ser a string `Approved` ou `Rejected`. Ausência, número ou valor desconhecido falham. Um pagamento rejeitado é um evento válido.

O roteador resolve `Func<UserCreatedEvent, Task>` ou `Func<PaymentProcessedEvent, Task>` no escopo corrente. Apenas os testes fornecem processadores simulados. Os responsáveis pelas próximas integrações devem adaptar os processadores do EP02, definir o que constitui sucesso durável e garantir idempotência por evento. Uma reentrega pode ocorrer depois de um efeito externo. Não concluir a tarefa com sucesso se o resultado for incerto. O EP02-01 não implementa Inbox, envio de e-mail ou deduplicação de negócio.

### Confirmação, falhas e retentativas

1. Antes de abrir escopos, o handler rejeita evento ou coleção ausente, registro nulo e `MessageId` vazio, com espaços ou repetido. Um lote vazio retorna uma lista vazia. Falha de inicialização da raiz ou criação do escopo invalida a invocação.
2. A execução é sequencial. Corpo vazio gera falha individual sem abrir escopo. Para cada registro encaminhado, o handler cria um `AsyncServiceScope` e aguarda o descarte mesmo se houver exceção. Falhas de ARN, JSON, versão, resolução, processamento ou descarte entram na resposta. O próximo registro continua.
3. Com 500 ms ou menos disponíveis, o handler devolve todos os registros restantes. Cancelamento inclui também o registro corrente. A margem é provisória. Um timeout fatal pode impedir a resposta e causar reentrega de todo o lote.
4. Com `ReportBatchItemFailures`, o mapping usa o `MessageId` do SQS para identificar falhas. A Lambda não exclui mensagens nem publica na DLQ. Após a visibilidade expirar, falhas podem voltar à origem. A política de cada fila determina o redrive para sua DLQ, com `maxReceiveCount = 5` na referência compartilhada.

Exemplo de resposta quando apenas a segunda mensagem falha:

```json
{
  "batchItemFailures": [
    { "itemIdentifier": "msg-002" }
  ]
}
```

Os logs registram quantidades de registros, sucessos, falhas e pendentes, sem corpo nem dados pessoais. Pendentes já estão incluídos nas falhas. Uma invocação concluída normalmente pode ter falhas individuais.

## Infraestrutura declarada

O [módulo filho](../terraform/modules/notifications-lambda/README.md) está neste repositório. O projeto raiz definitivo ainda precisa receber o módulo, configurar provider, região e state e fornecer `function_name`, `environment` (`lab` ou `shared`), `package_path`, `execution_role_arn`, ARNs e visibilidades. As `tags` adicionais são opcionais. A integração consulta os valores fornecidos pelo responsável da Infra. O módulo não lê state remoto.

- **Artefato.** O [script](../scripts/package-lambda.ps1) publica Release para `net8.0`, sem runtime embutido, confere dependências e confronta o método com [main.tf](../terraform/modules/notifications-lambda/main.tf). O ZIP fica em `artifacts/notifications-lambda/FCG.Notifications.Lambda.zip`. Forneça seu caminho absoluto ao executor. O script exibe SHA-256 hexadecimal e o Terraform calcula `filebase64sha256` para `source_code_hash`. Guarde o ZIP aprovado junto de sua revisão e hash.
- **Função.** Arquitetura `x86_64`, runtime declarado `dotnet8`, handler `FCG.Notifications.Lambda::FCG.Notifications.Lambda.NotificationsFunction::FunctionHandler`.
- **Filas.** A referência é `FCG-FIAP-Repo-Infra`, revisão `c11ab53`, em `terraform/environments/dev/messaging.tf` e `outputs.tf`. Use os ARNs de `messaging.queues` com os nomes da tabela, incluindo o prefixo físico do ambiente no ARN. Os [dois mappings](../terraform/modules/notifications-lambda/event-source-mappings.tf) usam os mesmos valores que a função. Não duplicar filas, DLQs ou tópicos.
- **IAM.** O [submódulo IAM](../terraform/modules/notifications-lambda/iam/main.tf) gera documentos. O proprietário da role externa configura confiança em `lambda.amazonaws.com` para `sts:AssumeRole` e vincula a política antes da criação dos mappings. Somente `sqs:ReceiveMessage`, `sqs:DeleteMessage` e `sqs:GetQueueAttributes` nas duas origens. A referência usa SSE-SQS e não requer KMS.
- **Logs.** O [grupo da função](../terraform/modules/notifications-lambda/iam.tf) é criado antes dela em `/aws/lambda/<function_name>`, com retenção de 14 dias. A role pode criar streams e publicar eventos somente nesse grupo. Os [outputs](../terraform/modules/notifications-lambda/outputs.tf) incluem nome e ARN da função, hash, UUIDs dos mappings, ARN do grupo e os documentos `trust_policy_json` e `execution_policy_json`.

### Dimensionamento provisório

| Parâmetro | Valor de referência | Consequência |
| --- | --- | --- |
| Memória e timeout | 256 MB e 5 s | O timeout cobre o lote inteiro. Medir com os processadores reais. |
| Lote e janela | 1 mensagem e 0 s | Lotes acima de 10 exigem janela de pelo menos 1 s. O laboratório usa lotes maiores sem alterar esses padrões. |
| Concorrência máxima | 2 por mapping | Até 4 invocações simultâneas provenientes das duas filas quando ativas. |
| Concorrência reservada | 5 | Deve cobrir a soma dos limites. Verificar a cota regional mesmo com gatilhos inativos. |
| Visibilidade | 30 s por fila | Mínimo de `6 × timeout + janela`. Com 5 s e janela zero não sobra margem. |

A visibilidade não aparece no output compartilhado. Confirme com a Infra os dois valores obrigatórios das [variáveis](../terraform/modules/notifications-lambda/variables.tf). Exemplo para a referência atual:

```hcl
user_created_visibility_timeout_seconds      = 30
payment_processed_visibility_timeout_seconds = 30
```

## Reproduzir as verificações locais

Execute na raiz de FCG.NotificationsAPI. Pare se qualquer etapa falhar. Use runtime .NET 8 para executar os testes, SDK com suporte a `.slnx` e `net8.0` (validado com SDK 10.0.405), PowerShell 7.4 ou superior, Git e Terraform 1.17.3. O módulo aceita Terraform 1.11 até antes de 2.0 e AWS Provider `~> 6.75.0`. O lock usado nas validações fixa 6.75.0.

**Revisão obrigatória do runtime.** A [AWS](https://docs.aws.amazon.com/lambda/latest/dg/runtime-support-policy.html) lista `dotnet8` como depreciado desde 10/11/2026, data do [fim do suporte da Microsoft](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). O alvo atual reproduz a baseline. Antes de implantar, o grupo deve aprovar um runtime suportado, alinhar projeto, pacote, pipeline e Terraform e repetir as validações.

### Solução e pacote

```powershell
dotnet restore FCG.Notifications.slnx -m:1
dotnet build FCG.Notifications.slnx --no-restore -m:1
dotnet test FCG.Notifications.slnx --no-build -m:1
pwsh -NoProfile -File ./scripts/package-lambda.ps1 -NoRestore
```

O build trata avisos como erros. Se apenas a consulta de vulnerabilidades estiver indisponível, o restore local da baseline usou `dotnet restore FCG.Notifications.slnx -m:1 -p:WarningsNotAsErrors=NU1900`. A auditoria ficou habilitada. Repita com acesso ao NuGet antes de liberar o artefato. Use `-NoRestore` somente após restore compatível bem-sucedido.

### Terraform isolado

Use a [receita completa de cópia e validação](../terraform/modules/notifications-lambda/README.md#validar-sem-backend). Ela requer o checkout irmão `../FCG-FIAP-Repo-Infra` com a referência local `origin/develop` e o provider disponível no registry ou em cache configurado. O lock é lido via Git, sem acessar o backend. Para reproduzir a referência histórica se a branch avançar, confira o lock da revisão `c11ab53`.

Depois de preparar `$check` com os arquivos do módulo, `iam`, `tests` e o lock conforme a receita, as verificações são:

```powershell
terraform "-chdir=$check" fmt -recursive -check
terraform "-chdir=$check" init -backend=false -input=false -lockfile=readonly
terraform "-chdir=$check" validate
terraform "-chdir=$check" test
```

Os [16 cenários](../terraform/modules/notifications-lambda/tests/limits.tftest.hcl) usam provider simulado e apenas planejamento local. O arquivo usado como entrada do hash nos testes é `main.tf`. Isso não substitui a validação do ZIP.

### Laboratório isolado

No Windows, use Docker Desktop com motor Linux, acesso ao pipe local e imagem Moto Server `motoserver/moto:5.1.17` já disponível. O [script](../tests/lam11/Lam11.ps1) usa o build Debug acima, recusa contexto externo e cria um contêiner sem rede externa, portas publicadas ou volumes. A [ponte](../tests/lam11/bridge.py) aceita apenas o endpoint local do contêiner, com credenciais fictícias.

```powershell
pwsh -NoProfile -File ./tests/lam11/Lam11.ps1 -Action Verify
```

`Verify` inclui a limpeza em `finally`. Se houver interrupção, use apenas o identificador impresso pela execução e confira a confirmação de remoção. O [roteiro do laboratório](../tests/lam11/README.md) também detalha Start, Run e Stop.

```powershell
$p = Read-Host 'Identificador lam11 da execução interrompida'
./tests/lam11/Lam11.ps1 -Action Stop -Project $p
```

## Evidências do desenvolvimento independente

| Etapa | Evidência e limite |
| --- | --- |
| LAM-01 | Diagnóstico do host da Fase 2. Contratos reutilizáveis em Application, inicialização do host e serviços de infraestrutura separados da Lambda. |
| LAM-02 | Projeto, serializador e testes da Lambda adicionados à [solução](../FCG.Notifications.slnx). Baseline .NET de 61 aprovados. |
| LAM-03 | [Testes do bootstrap](../tests/FCG.Notifications.Lambda.UnitTests/LambdaBootstrapTests.cs) e [opções](../tests/FCG.Notifications.Lambda.UnitTests/SqsOptionsTests.cs). 73 aprovados. |
| LAM-04 | [Entrada SQS e isolamento de escopos](../tests/FCG.Notifications.Lambda.UnitTests/FunctionTests.cs). 85 aprovados. O tratamento de erros evoluiu na LAM-10. |
| LAM-05 | [Roteamento e validação dos contratos](../tests/FCG.Notifications.Lambda.UnitTests/SqsEventRouterTests.cs). 114 aprovados com processadores simulados. |
| LAM-06 | Publicação Release, inspeção do ZIP, conferência do handler e validação isolada do módulo. |
| LAM-07 | Dois mappings desabilitados, com ARNs compartilhados entre roteamento e gatilhos. |
| LAM-08 | Documentos IAM e grupo de logs declarados. A associação efetiva à role cabe à Infra. |
| LAM-09 | 15 testes Terraform de limites, visibilidade e concorrência. |
| LAM-10 | Resposta parcial serializada, falhas individuais e cancelamento. 122 aprovados no .NET e 16 no Terraform. |
| LAM-11 | [Quatro casos do laboratório](../tests/FCG.Notifications.Lambda.UnitTests/Lam11Tests.cs) incluídos na suíte .NET. Validação local Docker/Moto confirmada pelo responsável. |

Os números por etapa são acumulados. O resultado final é **142 aprovados, 0 falhas e 105 ignorados**. São 126 aprovados no .NET (58 unitários da aplicação, 66 da Lambda e 2 de integração) e 16 no Terraform. Os 105 testes de integração ignorados dependem de PostgreSQL e continuam sem evidência nesta execução. Houve oito avisos NU1900.

Na [homologação local](../tests/lam11/README.md), os quatro testes passaram em cerca de 39 s. Das cinco mensagens de cadastro, duas tiveram sucesso e três chegaram à DLQ. Dos quatro pagamentos, dois tiveram sucesso e dois chegaram à DLQ. O redrive ocorreu após cinco recebimentos. Ambas as origens terminaram vazias. O contêiner foi removido e nenhuma rede ou volume foi criado.

| Camada | O que foi verificado |
| --- | --- |
| Código .NET | Serialização AWS, `ProcessBatchAsync`, escopos, roteador, contratos e respostas parciais. O laboratório injeta a fábrica de escopos de teste. |
| Moto | Filas locais, recebimentos, visibilidade acelerada de 3 s e redrive automático. |
| Harness | Simula o mapping, monta lotes separados por origem, interpreta a resposta serializada e confirma apenas os sucessos locais. Os processadores são simulados. |
| AWS e integração coletiva | Pendentes o acionamento gerenciado, a raiz produtiva com processadores reais, IAM efetivo, métricas, tempos, duplicatas e efeitos de negócio. |

## Implantação futura — checklist de liberação

Nenhuma das ações operacionais abaixo foi executada como parte desta documentação.

- [ ] Confirmar repositório definitivo, proprietário do módulo, projeto raiz, state, pipeline e responsáveis pelo rollback.
- [ ] Revisar a depreciação do .NET 8, aprovar o alvo suportado e validar o pacote correspondente.
- [ ] Integrar os dois processadores reais. Testar idempotência, duplicatas, eventos fora de ordem e falhas após efeito externo.
- [ ] Reexecutar a auditoria NuGet e os testes PostgreSQL em ambiente descartável.
- [ ] Disponibilizar a execution role dedicada e confirmar confiança, políticas associadas, propagação e permissão do provisionador para passar a role.
- [ ] Conferir conta, região, prefixo, ARNs das duas origens e DLQs, entrega bruta quando houver SNS, criptografia, redrive e visibilidade.
- [ ] Validar cotas regionais, reserva, concorrência, memória, duração, tamanho do lote e capacidade dos serviços dependentes.
- [ ] Confirmar `ReportBatchItemFailures` nos dois mappings e compatibilidade com o ZIP aprovado.
- [ ] Conferir `messaging.probeEnabled` e `messaging.probeQueue`. Solicitar ao responsável a desativação segura da QueueProbe na fila de pagamento e aguardar o término das invocações. Identificar outros consumidores concorrentes.
- [ ] Obter aprovação do grupo para a mudança, a janela de operação e os critérios de interrupção.

### Ordem de implantação e ativação controlada

1. Após as aprovações, validar o pacote e preservar a revisão anterior recuperável. Confirmar os recursos externos e a propriedade do grupo de logs. Preparar a role pelo [contrato IAM](../terraform/modules/notifications-lambda/README.md#ordem-de-integração) antes dos mappings.
2. Integrar o módulo ao projeto raiz aprovado. Revisar as alterações esperadas para grupo de logs, função e dois mappings desabilitados. Interromper se houver mudanças em recursos compartilhados. Registrar hash, ARN da função e UUIDs dos mappings após a implantação futura.
3. Conferir a configuração efetiva e o conteúdo pendente nas filas. Os dois valores `enabled = false` são literais. Ativar exige mudança de código Terraform revisada pelo grupo. Não existe uma variável de ativação no módulo atual.
4. Começar em ambiente de homologação com apenas o mapping de cadastro e lote unitário. Validar sucesso, falha controlada, reentrega seletiva em ensaio com lote maior e ausência de efeitos duplicados. Repetir para pagamento somente após confirmar a saída da QueueProbe.
5. Monitorar contagens do handler, duração, erros, throttling, idade da mensagem mais antiga, mensagens em voo e DLQs. Interromper se houver confirmações indevidas, duplicatas de negócio, crescimento inesperado das filas ou falhas de permissão.

### Desativação, rollback e remoção

- **Pausar.** Desabilitar o mapping afetado pelo fluxo de mudança aprovado, ambos se a causa for comum. Confirmar o estado desabilitado e aguardar as invocações em andamento. Registrar mensagens pendentes e em voo, DLQs e logs. Preservar as filas e acompanhar a retenção.
- **Reverter.** Com consumo pausado, restaurar o último ZIP e configuração compatíveis e aprovados, inclusive o contrato de resposta parcial. Conferir o hash, reconciliar possíveis efeitos já realizados e repetir a ativação gradual. Se não houver versão segura, manter os mappings desabilitados. Não reativar a QueueProbe como contingência nem reenviar DLQs automaticamente.
- **Retirar a função.** Após aprovar o destino das mensagens e exportar os logs necessários, revisar no state proprietário a retirada dos dois mappings, da função e, por último, do grupo exclusivo de logs, se a retenção permitir. Solicitar ao proprietário da role a revisão de vínculos exclusivos. Preservar a role externa, as filas, DLQs, tópicos, políticas compartilhadas e outros states. Confirmar o inventário final.
