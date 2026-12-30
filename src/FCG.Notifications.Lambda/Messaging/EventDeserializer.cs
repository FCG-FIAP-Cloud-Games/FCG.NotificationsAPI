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

    internal static PaymentProcessedEvent ReadPayment(string body) =>
        PaymentEventReader.ReadPayment(body) ?? throw InvalidBody();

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
