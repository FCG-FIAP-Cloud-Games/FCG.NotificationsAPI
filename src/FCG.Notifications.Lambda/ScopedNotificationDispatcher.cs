using FCG.Notifications.Infrastructure.Delivery;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda;

public sealed class ScopedNotificationDispatcher(IServiceScopeFactory scopeFactory) : IServerlessNotificationDispatcher
{
    public async Task DispatchPendingAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PersistentNotificationDispatcher>()
            .RunOnceAsync(cancellationToken);
    }
}
