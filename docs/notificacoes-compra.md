# Confirmação de compra · [EP02-03](https://github.com/gapima/FCG/issues/92)

O [card EP02-03](https://github.com/gapima/FCG/issues/85) cobre a decisão de confirmar uma compra quando chega o resultado do pagamento. O código pode rodar uma vez por mensagem, sem iniciar a API, abrir conexão com o RabbitMQ ou manter estado na memória da Lambda entre execuções.

## Como validar

Na raiz do repositório, com o SDK do .NET 8 e o runtime de testes instalados, execute

```sh
dotnet test tests/FCG.Notifications.UnitTests --filter FullyQualifiedName~PurchaseNotificationProcessorTests
dotnet test tests/FCG.Notifications.Lambda.UnitTests --filter FullyQualifiedName~PurchaseNotificationRoutingTests
```

Os [testes](../tests/FCG.Notifications.UnitTests/PurchaseNotificationProcessorTests.cs) usam a montagem real da mensagem, com contatos, controle de duplicidade e envio simulados. Nenhum e-mail sai da máquina.

| Entrada | Resultado | Confirmações geradas |
| --- | --- | --- |
| [Aprovado](test-payloads/payment-processed.json) com contato disponível | `Sent` | Uma, com pedido, jogo, valor e moeda |
| [Recusado](test-payloads/payment-rejected.json) | `Rejected` | Nenhuma, mesmo sem contato cadastrado |
| [Sem status](test-payloads/payment-invalid.json), JSON malformado ou contrato incompatível | `Invalid` e motivo | Nenhuma |
| Mesmo evento ou mesmo pagamento já concluído com dados equivalentes | `Duplicate` | Nenhuma adicional |
| Mesmo identificador com dados de negócio incompatíveis | `Invalid` com `ConflictingPayment` | Nenhuma adicional |

`Sent` indica que o serviço de envio aceitou a mensagem e a reserva foi concluída. A entrega na caixa do destinatário depende do provedor.

## Da fila à confirmação

```text
Payments → SNS payment-processed → SQS notifications-payment-processed
                                        ↓ Body de um registro
                                  validar e reservar
                                    ├─ Rejected → concluir
                                    └─ Approved → buscar contato → enviar → concluir
```

O [contrato da Infra](https://github.com/FCG-FIAP-Cloud-Games/FCG-FIAP-Repo-Infra/blob/develop/docs/contratos.md) usa entrega direta do JSON do evento na fila. O [leitor](../src/FCG.Notifications.Application/Notifications/PaymentEventReader.cs) aceita nomes em camelCase ou PascalCase. O corpo deve ser um `PaymentProcessedEvent` v1, sem envelope do SNS ou MassTransit.

- `EventId`, `CorrelationId`, `PaymentId`, `OrderId`, `UserId` e `GameId` devem ser GUIDs válidos e não vazios.
- `OccurredAt` deve ser uma data ISO 8601 válida. `Amount` deve ser um número positivo e `Currency` deve ter três letras maiúsculas, como `BRL`.
- `Status` deve ser explicitamente `Approved` ou `Rejected`. No enum do projeto, zero significa aprovação. Por isso, o leitor recusa status ausente, numérico ou duplicado antes de converter o evento.

O [consumidor RabbitMQ](../src/FCG.Notifications.Infrastructure/Messaging/Consumers/PaymentProcessedEventConsumer.cs) continua atendendo o fluxo atual. O [processador](../src/FCG.Notifications.Application/Notifications/PurchaseNotificationProcessor.cs) reaproveita o contrato, o validador de identificadores e a [montagem da confirmação](../src/FCG.Notifications.Application/Notifications/IPurchaseConfirmationService.cs). O destinatário vem da projeção local de contatos, consultada pelo `UserId`. Um e-mail inserido no evento de pagamento é ignorado.

## Integração com os outros cards

**EP02-01 · Lambda.** O roteador usa a fila de origem e o leitor de pagamento v1. O corpo é lido uma única vez. O [adaptador](../src/FCG.Notifications.Lambda/Bootstrap/PurchaseNotificationRegistration.cs) recebe o evento tipado por `Func<PaymentProcessedEvent, Task>` e chama `ProcessPaymentAsync`. Para testar a regra sem Lambda, use `ProcessAsync(body, cancellationToken)`.

O [teste do lote](../tests/FCG.Notifications.Lambda.UnitTests/PurchaseNotificationRoutingTests.cs) registra `services.AddPurchaseNotifications()` com dependências simuladas antes de construir a raiz. O roteador, o processador e a montagem da confirmação são reais. Para ativar na aplicação, registrar primeiro os contatos, a reserva persistente, o remetente e o logger. Manter os gatilhos desligados até a homologação conjunta.

Na entrada SQS, JSON inválido ou conflito gera falha individual. O handler devolve o `MessageId` para nova tentativa e eventual DLQ conforme a política da fila. Recusa e duplicata concluída não falham. Uma exceção de envio ou reserva pendente impede a confirmação do registro. Não registrar corpo, e-mail ou conteúdo bruto das exceções.

**EP02-02 · Cadastro.** Alimentar `IUserEmailRepository` com o contato de `UserCreatedEvent`. Se o pagamento aprovado chegar primeiro, o processador libera a reserva e propaga a falha. Uma nova tentativa poderá confirmar a compra quando o contato estiver disponível.

**EP02-04 · Persistência e entrega.** A reserva de cadastro em `IIdempotencyStore` usa evento e consumidor. A compra precisa ainda identificar publicações diferentes do mesmo pagamento, detectar dados conflitantes e distinguir tentativas. Implementar [IPaymentInbox](../src/FCG.Notifications.Application/Abstractions/IPaymentInbox.cs) em armazenamento compartilhado e associar `INotificationSender` ao mecanismo de entrega. A implementação em memória existe apenas nos testes.

1. `TryBeginAsync` deve reservar atomicamente por evento e pagamento para este consumidor. `Completed` indica repetição, `Conflict` indica dados incompatíveis e `InProgress` exige nova tentativa. Só `Acquired` autoriza prosseguir.
2. Usar `attemptId` para que apenas o dono da reserva possa concluí-la ou liberá-la. O `CorrelationId` serve para rastreamento. Duas compras distintas do mesmo usuário podem compartilhar essa referência.
3. Se o envio falhar, o processador solicita `AbortAsync`. Se o envio retornar com sucesso e `CompleteAsync` falhar, a reserva fica pendente para reconciliação. Se a liberação falhar antes do envio, recuperar a reserva órfã sem liberar tentativas ainda ativas. Se o envio já puder ter ocorrido, verificar o histórico de entrega antes de tentar de novo. Um provedor pode aceitar a mensagem e perder a resposta, portanto a reserva sozinha não garante envio único.

O teste integrado da fila, da Lambda, da persistência e do provedor de e-mail fica para a união das quatro frentes.
