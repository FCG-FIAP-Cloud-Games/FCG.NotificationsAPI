using System.Net.Mail;
using FCG.Notifications.Application.Messaging.Contracts;

namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Valida o contrato mínimo exigido pelo Card 26 (#69) antes de processar
/// o UserCreatedEvent. Payload inválido não segue para o envio normal.
/// </summary>
public static class UserCreatedEventValidator
{
    /// <summary>Única versão do contrato aceita pelo processador serverless.</summary>
    public const int SupportedVersion = 1;

    /// <summary>
    /// Regra original, usada pelo consumer MassTransit. Mantida sem mudanças de
    /// comportamento (não verifica versão nem data) para não alterar o fluxo existente.
    /// </summary>
    public static bool IsValid(UserCreatedEvent @event) => FindContractViolation(@event) is null;

    /// <summary>
    /// Regra do processador serverless: a mesma regra de <see cref="IsValid"/>, mais data de
    /// ocorrência preenchida e versão suportada. Devolve o motivo ou null se o evento é válido.
    /// </summary>
    public static MotivoInvalidacao? Validate(UserCreatedEvent @event)
    {
        if (FindContractViolation(@event) is { } violation)
        {
            return violation;
        }

        if (@event.OccurredAt == default)
        {
            return MotivoInvalidacao.DataOcorrenciaInvalida;
        }

        if (@event.Version != SupportedVersion)
        {
            return MotivoInvalidacao.VersaoNaoSuportada;
        }

        return null;
    }

    private static MotivoInvalidacao? FindContractViolation(UserCreatedEvent @event)
    {
        if (@event.EventId == Guid.Empty)
        {
            return MotivoInvalidacao.EventIdVazio;
        }

        if (@event.CorrelationId == Guid.Empty)
        {
            return MotivoInvalidacao.CorrelationIdVazio;
        }

        if (@event.UserId == Guid.Empty)
        {
            return MotivoInvalidacao.UserIdVazio;
        }

        if (string.IsNullOrWhiteSpace(@event.Name))
        {
            return MotivoInvalidacao.NomeVazio;
        }

        if (string.IsNullOrWhiteSpace(@event.Email))
        {
            return MotivoInvalidacao.EmailVazio;
        }

        if (!MailAddress.TryCreate(@event.Email, out _))
        {
            return MotivoInvalidacao.EmailInvalido;
        }

        return null;
    }
}