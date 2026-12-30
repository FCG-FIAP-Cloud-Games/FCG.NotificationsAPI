using System.Text.Json.Nodes;
using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;
using FCG.Notifications.UnitTests.TestDoubles;
using Microsoft.Extensions.Logging;

namespace FCG.Notifications.UnitTests;

public class PurchaseNotificationProcessorTests
{
    private const string Email = "comprador@example.test";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly InMemoryUserEmailRepository _contacts = new();
    private readonly TestInbox _inbox = new();
    private readonly TestSender _sender = new();
    private readonly TestLogger _logger = new();

    private static string Payload(string name = "processed") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "test-payloads", $"payment-{name}.json"));

    private PurchaseNotificationProcessor Processor() =>
        new(_inbox, new PurchaseConfirmationService(_sender, _contacts), _sender, _logger);

    private async Task RegisterContactAsync()
    {
        var userId = Guid.Parse(JsonNode.Parse(Payload())!["userId"]!.GetValue<string>());
        await _contacts.UpsertAsync(userId, Email, DateTimeOffset.UtcNow, Ct);
    }

    [Fact]
    public async Task Aprovado_usa_projecao_local_e_preserva_ids_sem_expor_dados_nos_logs()
    {
        await RegisterContactAsync();
        var body = JsonNode.Parse(Payload())!.AsObject();
        body["email"] = "outro@example.test";

        var result = await Processor().ProcessAsync(body.ToJsonString(), Ct);

        Assert.Equal(PurchaseOutcome.Sent, result.Outcome);
        Assert.Equal(body["eventId"]!.ToString(), result.EventId.ToString());
        Assert.Equal(body["correlationId"]!.ToString(), result.CorrelationId.ToString());
        var message = Assert.Single(_sender.Messages);
        Assert.Equal(Email, message.Recipient);
        Assert.Equal("Compra confirmada", message.Subject);
        Assert.Contains(body["orderId"]!.ToString(), message.Body);
        Assert.Contains(body["gameId"]!.ToString(), message.Body);
        Assert.Contains("59.9 BRL", message.Body);
        Assert.Contains(body["eventId"]!.ToString(), _logger.Text);
        Assert.Contains(body["correlationId"]!.ToString(), _logger.Text);
        Assert.DoesNotContain(Email, _logger.Text);
        Assert.DoesNotContain(body["userId"]!.ToString(), _logger.Text);
        Assert.DoesNotContain(message.Body, _logger.Text);
    }

    [Fact]
    public async Task Recusado_em_PascalCase_conclui_sem_contato_e_sem_envio()
    {
        var body = Payload("rejected");
        var result = await Processor().ProcessAsync(body, Ct);

        Assert.Equal(PurchaseOutcome.Rejected, result.Outcome);
        Assert.Equal(JsonNode.Parse(body)!["EventId"]!.ToString(), result.EventId.ToString());
        Assert.Equal(PurchaseOutcome.Duplicate, (await Processor().ProcessAsync(body, Ct)).Outcome);
        Assert.Empty(_sender.Messages);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"message\":{\"email\":\"comprador@example.test\"}}")]
    public async Task Corpo_invalido_nao_reserva_nem_envia(string? body)
    {
        var result = await Processor().ProcessAsync(body, Ct);

        Assert.Equal(PurchaseOutcome.Invalid, result.Outcome);
        Assert.NotNull(result.Reason);
        Assert.Equal(0, _inbox.Attempts);
        Assert.Empty(_sender.Messages);
        Assert.DoesNotContain(Email, _logger.Text);
    }

    [Theory]
    [InlineData("""{"status":"\uD800"}""")]
    [InlineData("""{"\uD800":"Approved"}""")]
    [InlineData("""{"status":"Approved","version":1,"occurredAt":"2026-12-18T12:02:00Z","amount":59.9,"currency":"\uD800"}""")]
    public async Task Unicode_malformado_e_invalido_antes_da_reserva(string body)
    {
        var result = await Processor().ProcessAsync(body, Ct);

        Assert.Equal(PurchaseOutcome.Invalid, result.Outcome);
        Assert.Equal("InvalidJson", result.Reason);
        Assert.Equal(0, _inbox.Attempts);
        Assert.Empty(_sender.Messages);
    }

    [Fact]
    public async Task Ausencia_de_status_nao_assume_aprovacao_e_mantem_ids_validos()
    {
        var body = Payload("invalid");
        var result = await Processor().ProcessAsync(body, Ct);

        Assert.Equal(PurchaseOutcome.Invalid, result.Outcome);
        Assert.Equal("InvalidStatus", result.Reason);
        Assert.Equal(JsonNode.Parse(body)!["eventId"]!.ToString(), result.EventId.ToString());
        Assert.Equal(JsonNode.Parse(body)!["correlationId"]!.ToString(), result.CorrelationId.ToString());
        Assert.Equal(0, _inbox.Attempts);
        Assert.Empty(_sender.Messages);
    }

    [Theory]
    [InlineData("status", "0", "InvalidStatus")]
    [InlineData("status", "\"0\"", "InvalidStatus")]
    [InlineData("status", "\"Pending\"", "InvalidStatus")]
    [InlineData("status", "null", "InvalidStatus")]
    [InlineData("Status", "\"Rejected\"", "DuplicateField")]
    [InlineData("version", "2", "InvalidVersion")]
    [InlineData("occurredAt", "\"data inválida\"", "InvalidOccurredAt")]
    [InlineData("occurredAt", "null", "InvalidOccurredAt")]
    [InlineData("amount", "0", "InvalidAmount")]
    [InlineData("amount", "-1", "InvalidAmount")]
    [InlineData("amount", "\"59.90\"", "InvalidAmount")]
    [InlineData("currency", "\"brl\"", "InvalidCurrency")]
    [InlineData("currency", "\"BR\"", "InvalidCurrency")]
    [InlineData("eventId", "\"00000000-0000-0000-0000-000000000000\"", "InvalidId")]
    [InlineData("correlationId", "null", "InvalidId")]
    [InlineData("paymentId", "\"abc\"", "InvalidId")]
    [InlineData("orderId", "null", "InvalidId")]
    [InlineData("userId", "null", "InvalidId")]
    [InlineData("gameId", "null", "InvalidId")]
    public async Task Contrato_invalido_indica_motivo_sem_efeitos(string field, string json, string expected)
    {
        var body = JsonNode.Parse(Payload())!.AsObject();
        body[field] = JsonNode.Parse(json);
        var result = await Processor().ProcessAsync(body.ToJsonString(), Ct);

        Assert.Equal(PurchaseOutcome.Invalid, result.Outcome);
        Assert.Equal(expected, result.Reason);
        Assert.Equal(0, _inbox.Attempts);
        Assert.Empty(_sender.Messages);
    }

    [Fact]
    public async Task Reentrega_ou_novo_evento_do_mesmo_pagamento_nao_reenvia()
    {
        await RegisterContactAsync();
        await Processor().ProcessAsync(Payload(), Ct);
        var repeated = await Processor().ProcessAsync(Payload(), Ct);
        var other = JsonNode.Parse(Payload())!.AsObject();
        other["eventId"] = Guid.NewGuid();
        var samePayment = await Processor().ProcessAsync(other.ToJsonString(), Ct);

        Assert.Equal(PurchaseOutcome.Duplicate, repeated.Outcome);
        Assert.Equal(PurchaseOutcome.Duplicate, samePayment.Outcome);
        Assert.Single(_sender.Messages);

        other["status"] = "Rejected";
        var conflict = await Processor().ProcessAsync(other.ToJsonString(), Ct);
        Assert.Equal(PurchaseOutcome.Invalid, conflict.Outcome);
        Assert.Equal("ConflictingPayment", conflict.Reason);
        Assert.Single(_sender.Messages);
    }

    [Fact]
    public async Task Outro_pagamento_do_mesmo_usuario_gera_nova_confirmacao()
    {
        await RegisterContactAsync();
        await Processor().ProcessAsync(Payload(), Ct);
        var other = JsonNode.Parse(Payload())!.AsObject();
        other["eventId"] = Guid.NewGuid();
        other["paymentId"] = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        other["orderId"] = orderId;

        var result = await Processor().ProcessAsync(other.ToJsonString(), Ct);

        Assert.Equal(PurchaseOutcome.Sent, result.Outcome);
        Assert.Equal(2, _sender.Messages.Count);
        Assert.Contains(orderId.ToString(), _sender.Messages[1].Body);
    }

    [Fact]
    public async Task Reentrega_durante_envio_nao_rouba_a_reserva_da_primeira_tentativa()
    {
        await RegisterContactAsync();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _sender.Delivery = pending.Task;
        var first = Processor().ProcessAsync(Payload(), Ct);
        try
        {
            Assert.Single(_sender.Messages);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Processor().ProcessAsync(Payload(), Ct).WaitAsync(TimeSpan.FromSeconds(3), Ct));
            Assert.Equal(0, _inbox.Aborts);
        }
        finally
        {
            pending.SetResult();
        }

        Assert.Equal(PurchaseOutcome.Sent, (await first).Outcome);
        Assert.Equal(PurchaseOutcome.Duplicate, (await Processor().ProcessAsync(Payload(), Ct)).Outcome);
        Assert.Single(_sender.Messages);
    }

    [Fact]
    public async Task Compra_antes_do_cadastro_libera_reserva_e_pode_ser_reprocessada()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Processor().ProcessAsync(Payload(), Ct));
        Assert.Equal(1, _inbox.Aborts);
        Assert.Empty(_sender.Messages);

        await RegisterContactAsync();
        var result = await Processor().ProcessAsync(Payload(), Ct);
        Assert.Equal(PurchaseOutcome.Sent, result.Outcome);
        Assert.Single(_sender.Messages);
    }

    [Fact]
    public async Task Falha_no_envio_libera_reserva_sem_registrar_detalhes_do_provedor()
    {
        await RegisterContactAsync();
        _sender.Failure = new InvalidOperationException($"Falha para {Email}");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Processor().ProcessAsync(Payload(), Ct));
        Assert.DoesNotContain(Email, _logger.Text);
        Assert.Contains("Send", _logger.Text);
        Assert.Equal(1, _inbox.Aborts);

        _sender.Failure = null;
        Assert.Equal(PurchaseOutcome.Sent, (await Processor().ProcessAsync(Payload(), Ct)).Outcome);
        Assert.Single(_sender.Messages);
    }

    [Fact]
    public async Task Falha_ao_concluir_depois_do_envio_nao_libera_para_reenvio_automatico()
    {
        await RegisterContactAsync();
        _inbox.FailComplete = true;
        await Assert.ThrowsAsync<TimeoutException>(() => Processor().ProcessAsync(Payload(), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Processor().ProcessAsync(Payload(), Ct));

        Assert.Contains("Complete", _logger.Text);
        Assert.Equal(0, _inbox.Aborts);
        Assert.Single(_sender.Messages);
    }

    [Fact]
    public async Task Cancelamento_antes_do_inicio_nao_reserva()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Processor().ProcessAsync(Payload(), new CancellationToken(canceled: true)));
        Assert.Equal(0, _inbox.Attempts);
    }

    private sealed class TestSender : INotificationSender
    {
        public List<NotificationMessage> Messages { get; } = [];
        public Exception? Failure { get; set; }
        public Task Delivery { get; set; } = Task.CompletedTask;

        public Task SendAsync(NotificationMessage message, CancellationToken cancellationToken)
        {
            if (Failure is not null) throw Failure;
            Messages.Add(message);
            return Delivery;
        }
    }

    private sealed class TestLogger : ILogger<PurchaseNotificationProcessor>
    {
        public string Text { get; private set; } = string.Empty;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Text += formatter(state, exception) + exception;
    }

    // Dublê para o contrato da Inbox. A implementação compartilhada pertence ao EP02-04.
    private sealed class TestInbox : IPaymentInbox
    {
        private readonly Dictionary<Guid, PaymentProcessedEvent> _pending = [];
        private readonly List<PaymentProcessedEvent> _completed = [];
        public int Attempts { get; private set; }
        public int Aborts { get; private set; }
        public bool FailComplete { get; set; }

        public Task<PaymentReservation> TryBeginAsync(PaymentProcessedEvent payment, Guid attemptId, CancellationToken cancellationToken)
        {
            Attempts++;
            bool Matches(PaymentProcessedEvent item) => item.EventId == payment.EventId || item.PaymentId == payment.PaymentId;
            var prior = _completed.Find(Matches);
            if (prior is not null)
            {
                var same = prior.PaymentId == payment.PaymentId && prior.Status == payment.Status
                    && prior.UserId == payment.UserId && prior.OrderId == payment.OrderId
                    && prior.GameId == payment.GameId && prior.Amount == payment.Amount && prior.Currency == payment.Currency;
                return Task.FromResult(same ? PaymentReservation.Completed : PaymentReservation.Conflict);
            }
            if (_pending.Values.Any(Matches))
                return Task.FromResult(PaymentReservation.InProgress);

            _pending.Add(attemptId, payment);
            return Task.FromResult(PaymentReservation.Acquired);
        }

        public Task CompleteAsync(Guid attemptId, CancellationToken cancellationToken)
        {
            if (FailComplete) throw new TimeoutException();
            _completed.Add(_pending[attemptId]);
            _pending.Remove(attemptId);
            return Task.CompletedTask;
        }

        public Task AbortAsync(Guid attemptId, CancellationToken cancellationToken)
        {
            Aborts++;
            _pending.Remove(attemptId);
            return Task.CompletedTask;
        }
    }
}
