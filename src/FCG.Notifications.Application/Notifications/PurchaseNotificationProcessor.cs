using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using Microsoft.Extensions.Logging;

namespace FCG.Notifications.Application.Notifications;

public enum PurchaseOutcome { Sent, Rejected, Duplicate, Invalid }

public sealed record PurchaseResult(PurchaseOutcome Outcome, Guid? EventId, Guid? CorrelationId, string? Reason = null);

/// <summary>Processa uma confirmação de compra sem depender do transporte.</summary>
public sealed partial class PurchaseNotificationProcessor(
    IPaymentInbox inbox,
    IPurchaseConfirmationService confirmation,
    INotificationSender sender,
    ILogger<PurchaseNotificationProcessor> logger)
{
    public async Task<PurchaseResult> ProcessAsync(string? body, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var (payment, failure) = PaymentEventReader.Read(body);
        if (payment is null)
        {
            LogInvalid(logger, failure!.Reason, failure.EventId, failure.CorrelationId);
            return failure;
        }

        return await ProcessPaymentAsync(payment, cancellationToken);
    }

    public async Task<PurchaseResult> ProcessPaymentAsync(PaymentProcessedEvent payment, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(payment);
        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["EventId"] = payment.EventId,
            ["CorrelationId"] = payment.CorrelationId,
            ["PaymentId"] = payment.PaymentId,
            ["OrderId"] = payment.OrderId
        });

        PurchaseResult Result(PurchaseOutcome outcome, string? reason = null)
        {
            if (outcome == PurchaseOutcome.Invalid)
                LogInvalid(logger, reason, payment.EventId, payment.CorrelationId);
            else
                LogResult(logger, outcome, payment.EventId, payment.CorrelationId);
            return new(outcome, payment.EventId, payment.CorrelationId, reason);
        }

        if (!PaymentProcessedEventValidator.IsValid(payment) || payment.Version != 1 ||
            payment.OccurredAt == default || payment.Amount <= 0 ||
            payment.Currency is not { Length: 3 } || !payment.Currency.All(char.IsAsciiLetterUpper))
            return Result(PurchaseOutcome.Invalid, "InvalidPayment");

        var attemptId = Guid.NewGuid();
        var stage = "Reserve";
        var releaseOnFailure = false;
        try
        {
            switch (await inbox.TryBeginAsync(payment, attemptId, cancellationToken))
            {
                case PaymentReservation.Completed:
                    return Result(PurchaseOutcome.Duplicate);
                case PaymentReservation.Conflict:
                    return Result(PurchaseOutcome.Invalid, "ConflictingPayment");
                case PaymentReservation.InProgress:
                    throw new InvalidOperationException("Pagamento em processamento. Tente novamente.");
                case PaymentReservation.Acquired:
                    releaseOnFailure = true;
                    break;
                default:
                    throw new InvalidOperationException("Resultado de reserva desconhecido.");
            }

            var approved = payment.Status == PaymentStatus.Approved;
            if (approved)
            {
                stage = "Contact";
                var message = await confirmation.CreateMessageAsync(payment, cancellationToken);
                stage = "Send";
                await sender.SendAsync(message, cancellationToken);

                // Se o envio foi aceito e a conclusão falhou, liberar a reserva
                // permitiria um segundo envio antes da reconciliação.
                releaseOnFailure = false;
            }

            stage = "Complete";
            await inbox.CompleteAsync(attemptId, cancellationToken);
            return Result(approved ? PurchaseOutcome.Sent : PurchaseOutcome.Rejected);
        }
        catch
        {
            LogFailure(logger, stage, payment.EventId, payment.CorrelationId);
            if (releaseOnFailure)
                await AbortAsync(attemptId, payment);
            throw;
        }
    }

    private async Task AbortAsync(Guid attemptId, PaymentProcessedEvent payment)
    {
        // O token da execução pode já ter sido cancelado.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await inbox.AbortAsync(attemptId, timeout.Token);
        }
        catch (Exception)
        {
            // Preserva a falha original e evita registrar conteúdos vindos de terceiros.
            LogFailure(logger, "Abort", payment.EventId, payment.CorrelationId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "PaymentProcessedEvent inválido. Motivo={Reason} EventId={EventId} CorrelationId={CorrelationId}")]
    private static partial void LogInvalid(ILogger logger, string? reason, Guid? eventId, Guid? correlationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Compra {Outcome} EventId={EventId} CorrelationId={CorrelationId}")]
    private static partial void LogResult(ILogger logger, PurchaseOutcome outcome, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Falha na compra Etapa={Stage} EventId={EventId} CorrelationId={CorrelationId}")]
    private static partial void LogFailure(ILogger logger, string stage, Guid eventId, Guid correlationId);
}
