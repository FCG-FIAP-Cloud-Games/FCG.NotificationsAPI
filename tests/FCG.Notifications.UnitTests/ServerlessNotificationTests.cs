using System.Text.Json;
using Amazon.Lambda.SQSEvents;
using Amazon.Lambda.TestUtilities;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Infrastructure.Messaging.Processors;
using FCG.Notifications.Lambda;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FCG.Notifications.UnitTests;

public class ServerlessNotificationTests
{
    [Fact]
    public async Task Sqs_processor_accepts_raw_and_SNS_wrapped_events()
    {
        var userProcessor = new RecordingUserProcessor();
        var paymentProcessor = new RecordingPaymentProcessor();
        var processor = new SqsNotificationEventProcessor(userProcessor, paymentProcessor);
        var userEvent = new UserCreatedEvent(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            1, Guid.NewGuid(), "Test User", "user@example.test");
        var body = JsonSerializer.Serialize(userEvent);
        var wrappedEvent = userEvent with { EventId = Guid.NewGuid() };

        await processor.ProcessAsync(new SQSEvent.SQSMessage { Body = body }, CancellationToken.None);
        await processor.ProcessAsync(new SQSEvent.SQSMessage
        {
            Body = JsonSerializer.Serialize(new { Type = "Notification", Message = JsonSerializer.Serialize(wrappedEvent) })
        }, CancellationToken.None);

        Assert.Equal(2, userProcessor.Events.Count);
        Assert.Empty(paymentProcessor.Events);
        Assert.Equal([userEvent.EventId, wrappedEvent.EventId], userProcessor.Events.Select(item => item.EventId));
    }

    [Fact]
    public async Task Sqs_processor_dispatches_payment_events_to_the_payment_processor()
    {
        var userProcessor = new RecordingUserProcessor();
        var paymentProcessor = new RecordingPaymentProcessor();
        var processor = new SqsNotificationEventProcessor(userProcessor, paymentProcessor);
        var paymentEvent = new PaymentProcessedEvent(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow,
            1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 19.95m, "BRL", PaymentStatus.Approved);

        await processor.ProcessAsync(new SQSEvent.SQSMessage
        {
            Body = JsonSerializer.Serialize(paymentEvent)
        }, CancellationToken.None);

        Assert.Empty(userProcessor.Events);
        Assert.Equal(paymentEvent.EventId, Assert.Single(paymentProcessor.Events).EventId);
    }

    [Fact]
    public async Task Lambda_retries_only_the_failed_SQS_record()
    {
        var processor = new RecordingMessageProcessor("failed-message");
        var services = new ServiceCollection()
            .AddSingleton<INotificationEventProcessor>(processor)
            .AddSingleton<IServerlessNotificationDispatcher, RecordingDispatcher>()
            .BuildServiceProvider();
        var function = new NotificationsFunction(services.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<NotificationsFunction>.Instance);

        var result = await function.HandleSqsAsync(new SQSEvent
        {
            Records =
            [
                new SQSEvent.SQSMessage { MessageId = "accepted-message", Body = "{}" },
                new SQSEvent.SQSMessage { MessageId = "failed-message", Body = "{}" }
            ]
        }, new TestLambdaContext { RemainingTime = TimeSpan.FromMinutes(1) });

        Assert.Equal(["failed-message"], result.BatchItemFailures.Select(failure => failure.ItemIdentifier));
        Assert.Equal(["accepted-message", "failed-message"], processor.MessageIds);
    }

    [Fact]
    public async Task Sqs_processor_rejects_unknown_payload_for_broker_retry_and_DLQ()
    {
        var processor = new SqsNotificationEventProcessor(new RecordingUserProcessor(), new RecordingPaymentProcessor());

        await Assert.ThrowsAsync<JsonException>(() => processor.ProcessAsync(
            new SQSEvent.SQSMessage { Body = """{"eventId":"invalid"}""" }, CancellationToken.None));
    }

    private sealed class RecordingUserProcessor : IUserCreatedEventProcessor
    {
        public List<UserCreatedEvent> Events { get; } = [];
        public Task ProcessAsync(UserCreatedEvent message, CancellationToken cancellationToken)
        {
            Events.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingPaymentProcessor : IPaymentProcessedEventProcessor
    {
        public List<PaymentProcessedEvent> Events { get; } = [];
        public Task ProcessAsync(PaymentProcessedEvent message, CancellationToken cancellationToken)
        {
            Events.Add(message);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingMessageProcessor(string failedMessageId) : INotificationEventProcessor
    {
        public List<string> MessageIds { get; } = [];
        public Task ProcessAsync(SQSEvent.SQSMessage message, CancellationToken cancellationToken)
        {
            MessageIds.Add(message.MessageId);
            return message.MessageId == failedMessageId
                ? Task.FromException(new InvalidOperationException("simulated processing failure"))
                : Task.CompletedTask;
        }
    }

    private sealed class RecordingDispatcher : IServerlessNotificationDispatcher
    {
        public Task DispatchPendingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
