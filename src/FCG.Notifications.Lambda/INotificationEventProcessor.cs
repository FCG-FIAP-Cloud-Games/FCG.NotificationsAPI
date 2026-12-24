using Amazon.Lambda.SQSEvents;

namespace FCG.Notifications.Lambda;

public interface INotificationEventProcessor
{
    Task ProcessAsync(SQSEvent.SQSMessage message, CancellationToken cancellationToken);
}
