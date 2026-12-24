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

public interface IUserCreatedEventProcessor
{
    Task ProcessAsync(UserCreatedEvent message, CancellationToken cancellationToken);
}

public sealed partial class UserCreatedEventProcessor : IUserCreatedEventProcessor
{
    private readonly IWelcomeEmailService _welcomeEmailService;
    private readonly IUserEmailRepository _userEmailRepository;
    private readonly ILogger<UserCreatedEventProcessor> _logger;
    private readonly NotificationsDispatcherOptions _dispatcherOptions;
    private readonly IConfiguration? _configuration;
    private readonly IInboxStore? _inbox;
    private readonly IUnitOfWork? _unitOfWork;
    private readonly INotificationRepository? _notifications;

    public UserCreatedEventProcessor(
        IWelcomeEmailService welcomeEmailService,
        IUserEmailRepository userEmailRepository,
        ILogger<UserCreatedEventProcessor> logger)
    {
        _welcomeEmailService = welcomeEmailService;
        _userEmailRepository = userEmailRepository;
        _logger = logger;
        _dispatcherOptions = new NotificationsDispatcherOptions();
    }

    public UserCreatedEventProcessor(
        IWelcomeEmailService welcomeEmailService,
        IUserEmailRepository userEmailRepository,
        ILogger<UserCreatedEventProcessor> logger,
        NotificationsDispatcherOptions dispatcherOptions,
        IConfiguration configuration,
        IInboxStore inbox,
        IUnitOfWork unitOfWork,
        INotificationRepository notifications)
    {
        _welcomeEmailService = welcomeEmailService;
        _userEmailRepository = userEmailRepository;
        _logger = logger;
        _dispatcherOptions = dispatcherOptions;
        _configuration = configuration;
        _inbox = inbox;
        _unitOfWork = unitOfWork;
        _notifications = notifications;
    }

    public async Task ProcessAsync(UserCreatedEvent message, CancellationToken cancellationToken)
    {
        if (!UserCreatedEventValidator.IsValid(message))
        {
            LogInvalidPayload(_logger, message.EventId, message.CorrelationId);
            throw new PermanentMessageException($"UserCreatedEvent inválido: {message.EventId}");
        }

        LogProcessingStarted(_logger, message.EventId, message.CorrelationId);

        if (_dispatcherOptions.Enabled)
        {
            await _unitOfWork!.ExecuteInTransactionAsync(async token =>
            {
                if (!await _inbox!.TryReserveAsync(message.EventId, nameof(UserCreatedEventConsumer), token))
                    return;

                await _userEmailRepository.UpsertAsync(message.UserId, message.Email, message.OccurredAt, token);

                var destinationIds = GetDestinationIds();
                var notificationMessage = _welcomeEmailService.CreateMessage(message);
                foreach (var destinationId in destinationIds)
                {
                    var notification = new Notification(message.EventId, message.CorrelationId,
                        message.UserId, NotificationType.Welcome, message.UserId.ToString(),
                        message.UserId.ToString(), destinationId, notificationMessage.Recipient,
                        notificationMessage.Subject, notificationMessage.Body, DateTimeOffset.UtcNow);
                    await _notifications!.TryAddAsync(notification, token);
                }
            }, cancellationToken);
        }
        else
        {
            await _userEmailRepository.UpsertAsync(message.UserId, message.Email, message.OccurredAt, cancellationToken);
            await _welcomeEmailService.NotifyAsync(message, cancellationToken);
        }

        LogProcessingCompleted(_logger, message.EventId, message.CorrelationId);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Payload inválido para UserCreatedEvent | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogInvalidPayload(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processando UserCreatedEvent | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogProcessingStarted(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "UserCreatedEvent processado | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogProcessingCompleted(ILogger logger, Guid eventId, Guid correlationId);
}
