using FCG.Notifications.Application.Messaging.Contracts;

namespace FCG.Notifications.Application.Abstractions;

public enum PaymentReservation { InProgress, Acquired, Completed, Conflict }

/// <summary>
/// Reserva atômica da confirmação por EventId e PaymentId. A implementação
/// persistente deve concluir ou liberar somente a tentativa que reservou.
/// </summary>
public interface IPaymentInbox
{
    Task<PaymentReservation> TryBeginAsync(PaymentProcessedEvent payment, Guid attemptId, CancellationToken cancellationToken);
    Task CompleteAsync(Guid attemptId, CancellationToken cancellationToken);
    Task AbortAsync(Guid attemptId, CancellationToken cancellationToken);
}
