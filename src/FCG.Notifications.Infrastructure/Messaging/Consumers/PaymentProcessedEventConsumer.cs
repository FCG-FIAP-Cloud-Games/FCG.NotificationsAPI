using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Infrastructure.Messaging.Processors;
using MassTransit;

namespace FCG.Notifications.Infrastructure.Messaging.Consumers;

public sealed class PaymentProcessedEventConsumer : IConsumer<PaymentProcessedEvent>
{
    private readonly PaymentProcessedEventProcessor _processor;

    public PaymentProcessedEventConsumer(PaymentProcessedEventProcessor processor) => _processor = processor;

    public Task Consume(ConsumeContext<PaymentProcessedEvent> context) =>
        _processor.ProcessAsync(context.Message, context.CancellationToken);
}
