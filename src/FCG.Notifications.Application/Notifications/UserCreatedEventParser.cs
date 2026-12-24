using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using FCG.Notifications.Application.Messaging.Contracts;

namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Converte o corpo recebido (bytes UTF-8) em <see cref="UserCreatedEvent"/>.
/// Aceita JSON puro e o envelope do MassTransit (campo "message"), que é o
/// formato publicado hoje pelo UsersAPI. Qualquer corpo ilegível devolve false.
/// A leitura dos campos ignora maiúsculas/minúsculas (camelCase ou PascalCase).
/// </summary>
public static class UserCreatedEventParser
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static bool TryParse(ReadOnlyMemory<byte> corpo, [NotNullWhen(true)] out UserCreatedEvent? evento)
    {
        evento = null;

        try
        {
            using var documento = JsonDocument.Parse(corpo);
            var raiz = documento.RootElement;

            if (raiz.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            evento = ConteudoDoEvento(raiz).Deserialize<UserCreatedEvent>(Options);
            return evento is not null;
        }
        catch (JsonException)
        {
            evento = null;
            return false;
        }
    }

    private static JsonElement ConteudoDoEvento(JsonElement raiz)
    {
        foreach (var propriedade in raiz.EnumerateObject())
        {
            if (propriedade.Value.ValueKind == JsonValueKind.Object &&
                string.Equals(propriedade.Name, "message", StringComparison.OrdinalIgnoreCase))
            {
                return propriedade.Value;
            }
        }

        return raiz;
    }
}