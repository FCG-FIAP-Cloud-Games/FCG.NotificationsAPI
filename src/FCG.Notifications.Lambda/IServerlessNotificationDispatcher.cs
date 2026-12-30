namespace FCG.Notifications.Lambda;

public interface IServerlessNotificationDispatcher
{
    Task DispatchPendingAsync(CancellationToken cancellationToken);
}
