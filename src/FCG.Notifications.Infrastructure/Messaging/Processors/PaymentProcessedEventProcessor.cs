using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;
using FCG.Notifications.Domain.Notifications.Entities;
using FCG.Notifications.Domain.Notifications.Enums;
using FCG.Notifications.Infrastructure.Delivery;
using FCG.Notifications.Infrastructure.Messaging;
using FCG.Notifications.Infrastructure.Messaging.Consumers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FCG.Notifications.Infrastructure.Messaging.Processors;

public interface IPaymentProcessedEventProcessor
{
    Task ProcessAsync(PaymentProcessedEvent message, CancellationToken cancellationToken);
}

public sealed partial class PaymentProcessedEventProcessor : IPaymentProcessedEventProcessor
{
    private readonly IPurchaseConfirmationService _purchaseConfirmationService;
    private readonly ILogger<PaymentProcessedEventProcessor> _logger;
    private readonly NotificationsDispatcherOptions _dispatcherOptions;
    private readonly IConfiguration? _configuration;
    private readonly IInboxStore? _inbox;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly INotificationRepository? _notifications;

    public PaymentProcessedEventProcessor(
        IPurchaseConfirmationService purchaseConfirmationService,
        ILogger<PaymentProcessedEventProcessor> logger)
    {
        _purchaseConfirmationService = purchaseConfirmationService;
        _logger = logger;
        _dispatcherOptions = new NotificationsDispatcherOptions();
    }

    public PaymentProcessedEventProcessor(
        IPurchaseConfirmationService purchaseConfirmationService,
        ILogger<PaymentProcessedEventProcessor> logger,
        NotificationsDispatcherOptions dispatcherOptions,
        IConfiguration configuration,
        IInboxStore inbox,
        IUnitOfWork unitOfWork,
        INotificationRepository notifications)
    {
        _purchaseConfirmationService = purchaseConfirmationService;
        _logger = logger;
        _dispatcherOptions = dispatcherOptions;
        _configuration = configuration;
        _inbox = inbox;
        _unitOfWork = unitOfWork;
        _notifications = notifications;
    }

    public async Task ProcessAsync(PaymentProcessedEvent message, CancellationToken cancellationToken)
    {
        if (!PaymentProcessedEventValidator.IsValid(message))
        {
            LogInvalidPayload(_logger, message.EventId, message.CorrelationId, message.PaymentId, message.OrderId);
            throw new PermanentMessageException($"PaymentProcessedEvent {message.EventId} com payload inválido.");
        }

        if (_dispatcherOptions.Enabled)
        {
            await _unitOfWork!.ExecuteInTransactionAsync(async token =>
            {
                if (!await _inbox!.TryReserveAsync(message.EventId, nameof(PaymentProcessedEventConsumer), token))
                    return;

                var operationId = message.PaymentId.ToString();
                var existing = await _notifications!.LockBusinessOperationAsync(
                    operationId, NotificationType.PurchaseConfirmation, token);
                if (message.Status != PaymentStatus.Approved)
                {
                    if (existing.Count > 0)
                        throw new PermanentMessageException($"Resultado conflitante para PaymentId {message.PaymentId}.");
                    return;
                }

                var notificationMessage = await _purchaseConfirmationService.CreateMessageAsync(message, token);
                if (existing.Any(notification => notification.UserId != message.UserId
                    || notification.Subject != notificationMessage.Subject
                    || notification.Body != notificationMessage.Body))
                    throw new PermanentMessageException($"Dados conflitantes para PaymentId {message.PaymentId}.");

                foreach (var destinationId in GetDestinationIds())
                {
                    if (existing.Any(notification => notification.SmtpDestinationId == destinationId))
                        continue;

                    _notifications.Add(new Notification(message.EventId, message.CorrelationId, message.UserId,
                        NotificationType.PurchaseConfirmation, operationId, message.UserId.ToString(), destinationId,
                        notificationMessage.Recipient, notificationMessage.Subject, notificationMessage.Body,
                        DateTimeOffset.UtcNow));
                }
            }, cancellationToken);

            LogPersisted(_logger, message.EventId, message.PaymentId, message.Status);
            return;
        }

        if (message.Status != PaymentStatus.Approved)
        {
            LogPaymentNotApproved(_logger, message.EventId, message.CorrelationId, message.PaymentId,
                message.OrderId, message.Status);
            return;
        }

        LogProcessingStarted(_logger, message.EventId, message.CorrelationId, message.PaymentId,
            message.OrderId, message.Status);
        await _purchaseConfirmationService.NotifyAsync(message, cancellationToken);
        LogProcessingCompleted(_logger, message.EventId, message.CorrelationId, message.PaymentId, message.OrderId);
    }

    private string[] GetDestinationIds()
    {
        var sections = _configuration!.GetSection("Smtp:Destinations").GetChildren().ToArray();
        if (sections.Length == 0)
            sections = [_configuration.GetSection("Smtp")];

        var ids = sections.Select(section => section["Id"]).ToArray();
        if (ids.Any(id => string.IsNullOrWhiteSpace(id) || id.Length > 100)
            || ids.Distinct(StringComparer.Ordinal).Count() != ids.Length)
            throw new InvalidOperationException("Destinos persistentes exigem Id explícito, único e estável de até 100 caracteres.");

        return ids.OrderBy(id => id, StringComparer.Ordinal).Select(id => id!).ToArray();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payload inválido para PaymentProcessedEvent {EventId} (CorrelationId: {CorrelationId}, PaymentId: {PaymentId}, OrderId: {OrderId})")]
    private static partial void LogInvalidPayload(ILogger logger, Guid eventId, Guid correlationId, Guid paymentId, Guid orderId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Evento de pagamento processado no modo persistente. EventId={EventId}, PaymentId={PaymentId}, Status={Status}")]
    private static partial void LogPersisted(ILogger logger, Guid eventId, Guid paymentId, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "PaymentProcessedEvent {EventId} com Status {Status} não gera confirmação (PaymentId: {PaymentId}, OrderId: {OrderId}, CorrelationId: {CorrelationId})")]
    private static partial void LogPaymentNotApproved(ILogger logger, Guid eventId, Guid correlationId, Guid paymentId, Guid orderId, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processando confirmação de compra para PaymentProcessedEvent {EventId}, Status {Status} (PaymentId: {PaymentId}, OrderId: {OrderId}, CorrelationId: {CorrelationId})")]
    private static partial void LogProcessingStarted(ILogger logger, Guid eventId, Guid correlationId, Guid paymentId, Guid orderId, PaymentStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Confirmação de compra enviada para PaymentProcessedEvent {EventId} (PaymentId: {PaymentId}, OrderId: {OrderId}, CorrelationId: {CorrelationId})")]
    private static partial void LogProcessingCompleted(ILogger logger, Guid eventId, Guid correlationId, Guid paymentId, Guid orderId);
}
