using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Infrastructure.Messaging.Processors;
using MassTransit;

namespace FCG.Notifications.Infrastructure.Messaging.Consumers;

public sealed class UserCreatedEventConsumer : IConsumer<UserCreatedEvent>
{
    private readonly UserCreatedEventProcessor _processor;

    public UserCreatedEventConsumer(UserCreatedEventProcessor processor) => _processor = processor;

    public Task Consume(ConsumeContext<UserCreatedEvent> context) =>
        _processor.ProcessAsync(context.Message, context.CancellationToken);
}
