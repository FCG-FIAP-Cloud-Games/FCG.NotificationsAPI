using System.Text.Json;
using FCG.Notifications.Infrastructure.Messaging.Processors;
using FCG.Notifications.Application.Messaging.Contracts;
using Amazon.Lambda.SQSEvents;

namespace FCG.Notifications.Lambda;

public sealed class SqsNotificationEventProcessor(
    IUserCreatedEventProcessor userCreatedProcessor,
    IPaymentProcessedEventProcessor paymentProcessedProcessor) : INotificationEventProcessor
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public async Task ProcessAsync(SQSEvent.SQSMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        using var document = JsonDocument.Parse(ExtractPayload(message.Body));
        var payload = document.RootElement;
        if (payload.ValueKind != JsonValueKind.Object)
            throw new JsonException("SQS message payload must be a JSON object.");

        if (HasProperty(payload, "paymentId"))
        {
            var payment = payload.Deserialize<PaymentProcessedEvent>(SerializerOptions)
                ?? throw new JsonException("PaymentProcessedEvent payload is empty.");
            await paymentProcessedProcessor.ProcessAsync(payment, cancellationToken);
            return;
        }

        if (HasProperty(payload, "userId") && HasProperty(payload, "email") && HasProperty(payload, "name"))
        {
            var user = payload.Deserialize<UserCreatedEvent>(SerializerOptions)
                ?? throw new JsonException("UserCreatedEvent payload is empty.");
            await userCreatedProcessor.ProcessAsync(user, cancellationToken);
            return;
        }

        throw new JsonException("SQS message does not match a supported notification event.");
    }

    private static string ExtractPayload(string body)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("SQS message payload must be a JSON object.");

        if (TryGetProperty(root, "Type", out var type)
            && string.Equals(type.GetString(), "Notification", StringComparison.Ordinal)
            && TryGetProperty(root, "Message", out var message)
            && message.ValueKind == JsonValueKind.String)
            return message.GetString()!;

        return body;
    }

    private static bool HasProperty(JsonElement element, string name) =>
        TryGetProperty(element, name, out _);

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
