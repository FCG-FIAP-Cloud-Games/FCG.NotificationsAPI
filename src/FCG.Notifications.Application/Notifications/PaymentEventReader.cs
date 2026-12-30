using System.Text.Json;
using FCG.Notifications.Application.Messaging.Contracts;

namespace FCG.Notifications.Application.Notifications;

public static class PaymentEventReader
{
    public static PaymentProcessedEvent? ReadPayment(string? body) => Read(body).Payment;

    internal static (PaymentProcessedEvent? Payment, PurchaseResult? Failure) Read(string? body)
    {
        Guid? eventId = null;
        Guid? correlationId = null;
        (PaymentProcessedEvent?, PurchaseResult) Invalid(string reason) =>
            (null, new(PurchaseOutcome.Invalid, eventId, correlationId, reason));

        if (string.IsNullOrWhiteSpace(body))
            return Invalid("InvalidJson");

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return Invalid("InvalidJson");

            // O publicador usa camelCase e os exemplos da Infra usam PascalCase.
            var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in document.RootElement.EnumerateObject())
                if (!fields.TryAdd(field.Name, field.Value))
                    return Invalid("DuplicateField");

            JsonElement Field(string name) => fields.GetValueOrDefault(name);
            Guid Id(string name) => Field(name) is { ValueKind: JsonValueKind.String } value
                && value.TryGetGuid(out var id) ? id : Guid.Empty;

            eventId = Id("EventId");
            correlationId = Id("CorrelationId");
            if (eventId == Guid.Empty) eventId = null;
            if (correlationId == Guid.Empty) correlationId = null;

            // Approved vale zero no enum. Nunca inferir aprovação de um campo ausente ou numérico.
            var statusField = Field("Status");
            var status = statusField.ValueKind == JsonValueKind.String ? statusField.GetString() : null;
            if (status is not ("Approved" or "Rejected"))
                return Invalid("InvalidStatus");

            var version = Field("Version");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var v) || v != 1)
                return Invalid("InvalidVersion");

            var date = Field("OccurredAt");
            if (date.ValueKind != JsonValueKind.String || !date.TryGetDateTimeOffset(out var occurredAt) || occurredAt == default)
                return Invalid("InvalidOccurredAt");

            var amount = Field("Amount");
            if (amount.ValueKind != JsonValueKind.Number || !amount.TryGetDecimal(out var price) || price <= 0)
                return Invalid("InvalidAmount");

            var currency = Field("Currency");
            if (currency.ValueKind != JsonValueKind.String || currency.GetString() is not { Length: 3 } code
                || !code.All(char.IsAsciiLetterUpper))
                return Invalid("InvalidCurrency");

            var payment = new PaymentProcessedEvent(
                eventId.GetValueOrDefault(), correlationId.GetValueOrDefault(), occurredAt, v,
                Id("PaymentId"), Id("OrderId"), Id("UserId"), Id("GameId"), price, code,
                status == "Approved" ? PaymentStatus.Approved : PaymentStatus.Rejected);

            return PaymentProcessedEventValidator.IsValid(payment) ? (payment, null) : Invalid("InvalidId");
        }
        // O JsonDocument pode adiar a validação do par UTF-16 até a leitura do nome ou valor.
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return Invalid("InvalidJson");
        }
    }
}
