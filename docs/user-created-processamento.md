# Processamento do `UserCreatedEvent` (execução serverless)

Este documento registra o mapeamento da implementação existente, as regras reaproveitadas e o desenho do
processador `ProcessadorUserCreated`, que roda sem MassTransit, banco ou AWS.

## 1. Como era (consumer MassTransit)

`UserCreatedEventConsumer` (Infrastructure) recebe o evento do RabbitMQ e:

1. valida com `UserCreatedEventValidator.IsValid` (inválido → `PermanentMessageException`, sem retentativa);
2. no **modo direto**: grava a projeção `userId → e-mail` (`IUserEmailRepository.UpsertAsync`) e envia as
   boas-vindas (`IWelcomeEmailService.NotifyAsync`), **sem idempotência**;
3. no **modo persistente** (`NotificationsDispatcher:Enabled`): dentro de uma transação, reserva o evento no
   Inbox (`IInboxStore`), grava a projeção e cria uma `Notification` por destino SMTP; um dispatcher em
   background envia depois.

## 2. O que foi reaproveitado e o que ficou de fora

| Peça | Decisão |
|---|---|
| Contrato `UserCreatedEvent` | Reaproveitado sem mudanças |
| `UserCreatedEventValidator` | Reaproveitado; ganhou `Validate` (devolve o motivo, checa data e versão). `IsValid` não mudou |
| `WelcomeEmailService.CreateMessage` / `NotifyAsync` | Reaproveitado; texto das boas-vindas inalterado |
| `INotificationSender` | Reaproveitado como porta de envio |
| `IUserEmailRepository` | Reaproveitado: a projeção continua gravada pelo `UserCreatedEvent`, pois a confirmação de compra lê o e-mail dali |
| `IInboxStore` (EF, exige transação) | **Não serve** para execução efêmera; substituído pela porta `IIdempotencyStore` |
| Inbox + `Notification` + dispatcher (modo persistente) | **Fora do caminho serverless**: pressupõe processo de longa duração |
| `PermanentMessageException` (Infrastructure) | Não usada no núcleo: a Application não referencia a Infrastructure. Falha permanente vira `StatusProcessamento.Invalido` |

## 3. Fluxo do `ProcessadorUserCreated`

```
corpo (JSON puro ou envelope MassTransit)
  → UserCreatedEventParser.TryParse            ilegível → Invalido (JsonInvalido)
  → UserCreatedEventValidator.Validate         fora do contrato → Invalido (motivo)
  → IIdempotencyStore.TryBeginAsync
        AlreadyCompleted → Duplicado (nada é enviado)
        InProgress       → ProcessamentoEmAndamentoException (transitória)
        Reserved         ↓
  → IUserEmailRepository.UpsertAsync           projeção de e-mail
  → IWelcomeEmailService.NotifyAsync           envio das boas-vindas
  → IIdempotencyStore.CompleteAsync            → Processado
  (qualquer exceção acima: AbortAsync libera a reserva e a exceção sobe)
```

## 4. Contrato de falhas

| Situação | O que o processador faz | O que o chamador deve fazer |
|---|---|---|
| Corpo ilegível ou evento fora do contrato | Devolve `Invalido` com o motivo (sem exceção) | **Não retentar** (falha permanente) |
| Evento já processado | Devolve `Duplicado` | Confirmar a mensagem |
| Outra execução está processando | Lança `ProcessamentoEmAndamentoException` | Tentar de novo mais tarde |
| Falha de envio ou de persistência | Libera a reserva e relança a exceção | Tentar de novo (transitória) |

Regra simples para quem chama: **exceção = transitória; `Invalido` = permanente**.

Motivos possíveis (`MotivoInvalidacao`): `JsonInvalido`, `EventIdVazio`, `CorrelationIdVazio`, `UserIdVazio`,
`NomeVazio`, `EmailVazio`, `EmailInvalido`, `DataOcorrenciaInvalida`, `VersaoNaoSuportada`.

## 5. Idempotência

`IIdempotencyStore` separa **reservar**, **concluir** e **liberar**. A implementação persistente ainda não
existe; os testes usam `InMemoryIdempotencyStore`.

Limitação conhecida (entrega *at-least-once*): se o e-mail for enviado e a conclusão (`CompleteAsync`) falhar,
a reserva é liberada e a nova tentativa pode enviar o e-mail uma segunda vez. Nenhum mecanismo de idempotência
elimina essa janela sem a cooperação do provedor de e-mail.

## 6. Logs e dados pessoais

Os logs do processador usam um escopo estruturado com `EventId` e `CorrelationId`; mensagens de rejeição
também carregam o motivo. **Nunca** registram nome nem e-mail. Um teste automatizado
(`Logs_trazem_os_ids_e_nunca_nome_ou_email`) verifica os logs e o escopo.

## 7. `EventId` e `CorrelationId`

Preservados no `ResultadoProcessamento` e em todos os logs. O `NotificationMessage` (`Recipient`, `Subject`,
`Body`) **não** foi alterado: acrescentar os IDs afetaria todos os senders; fica como evolução.

## 8. Decisões deste card

- O consumer MassTransit **não foi alterado**: ainda não há implementação persistente de `IIdempotencyStore`
  para ligá-lo ao núcleo, e `IsValid` continua sem checar versão para não mudar o comportamento atual.
- O `ProcessadorUserCreated` **não é registrado no DI da API**: faltaria o `IIdempotencyStore` e a API falharia
  na subida (validação do container no ambiente Development). Quem hospedar o processador registra as portas.
- O processador aceita JSON puro e o envelope do MassTransit (formato publicado pelo UsersAPI hoje).

## 9. Como validar sem nenhuma infraestrutura

```bash
dotnet test tests/FCG.Notifications.UnitTests/FCG.Notifications.UnitTests.csproj
```

Cenários cobertos: evento válido, inválido (cada motivo), duplicado, falha transitória com nova tentativa,
reserva em andamento, envelope MassTransit e ausência de dados pessoais nos logs.

Payloads em [`docs/test-payloads/`](test-payloads/):

| Arquivo | Resultado no processador |
|---|---|
| `user-created.json` | `Processado` |
| `user-created-masstransit-envelope.json` | `Processado` (envelope MassTransit) |
| `user-created-invalid-email.json` | `Invalido` / `EmailInvalido` |
| `user-created-invalid-version.json` | `Invalido` / `VersaoNaoSuportada` |
| `user-created-missing-name.json` | `Invalido` / `NomeVazio` |
| `user-created.json` processado duas vezes | `Processado`, depois `Duplicado` |
| `user-created-duplicate.json` após `user-created.json` | `Duplicado` (mesmo `EventId`) |

> O consumer MassTransit atual não verifica a versão: `user-created-invalid-version.json` publicado no
> RabbitMQ ainda é aceito por ele. A rejeição por versão vale para o processador.
