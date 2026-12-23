using System.Text.Json;
using FCG.Notifications.Application.Messaging.Contracts;
using FCG.Notifications.Application.Notifications;

namespace FCG.Notifications.Lambda.Messaging;

internal static class EventDeserializer
{
    internal static UserCreatedEvent ReadUser(string body) => Read(body, fields =>
    {
        var user = new UserCreatedEvent(
            fields["EventId"].GetGuid(), fields["CorrelationId"].GetGuid(),
            fields["OccurredAt"].GetDateTimeOffset(), fields["Version"].GetInt32(),
            fields["UserId"].GetGuid(), fields["Name"].GetString()!, fields["Email"].GetString()!);

        return UserCreatedEventValidator.IsValid(user) ? user : throw InvalidBody();
    });

    internal static PaymentProcessedEvent ReadPayment(string body) => Read(body, fields =>
    {
        // O valor zero do enum representa Approved. Nunca inferir aprovação por omissão.
        var status = fields["Status"].GetString() switch
        {
            nameof(PaymentStatus.Approved) => PaymentStatus.Approved,
            nameof(PaymentStatus.Rejected) => PaymentStatus.Rejected,
            _ => throw InvalidBody()
        };

        var payment = new PaymentProcessedEvent(
            fields["EventId"].GetGuid(), fields["CorrelationId"].GetGuid(),
            fields["OccurredAt"].GetDateTimeOffset(), fields["Version"].GetInt32(),
            fields["PaymentId"].GetGuid(), fields["OrderId"].GetGuid(),
            fields["UserId"].GetGuid(), fields["GameId"].GetGuid(),
            fields["Amount"].GetDecimal(), fields["Currency"].GetString()!, status);

        return PaymentProcessedEventValidator.IsValid(payment) && !string.IsNullOrWhiteSpace(payment.Currency)
            ? payment : throw InvalidBody();
    });

    private static T Read<T>(string body, Func<Dictionary<string, JsonElement>, T> create)
        where T : IEventEnvelope
    {
        try
        {
            // O Body já contém o evento bruto. Rejeitar campos duplicados inclusive entre grafias.
            using var document = JsonDocument.Parse(body);
            var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!fields.TryAdd(property.Name, property.Value))
                    throw InvalidBody();
            }

            var message = create(fields);
            if (message.Version != 1 || message.OccurredAt == default)
                throw InvalidBody();

            return message;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException
            or FormatException or InvalidOperationException or ArgumentException)
        {
            throw InvalidBody();
        }
    }

    private static InvalidDataException InvalidBody() => new("Evento inválido ou incompatível com a versão 1.");
}
