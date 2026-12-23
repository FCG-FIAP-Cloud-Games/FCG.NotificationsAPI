using FCG.Notifications.Application.Abstractions;
using FCG.Notifications.Application.Messaging.Contracts;
using Microsoft.Extensions.Logging;

namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Núcleo do processamento do UserCreatedEvent: valida o contrato, reserva o evento
/// (idempotência), grava a projeção de e-mail, envia a notificação de boas-vindas e conclui.
/// Não conhece MassTransit, EF, RabbitMQ nem AWS. Os logs carregam somente EventId,
/// CorrelationId e o motivo da rejeição: nunca nome nem e-mail.
/// </summary>
public sealed partial class ProcessadorUserCreated(
    IWelcomeEmailService boasVindas,
    IUserEmailRepository emails,
    IIdempotencyStore idempotencia,
    ILogger<ProcessadorUserCreated> logger) : IProcessadorUserCreated
{
    public async Task<ResultadoProcessamento> ProcessarAsync(
        ReadOnlyMemory<byte> corpo,
        CancellationToken cancellationToken)
    {
        if (!UserCreatedEventParser.TryParse(corpo, out var evento))
        {
            LogCorpoInvalido(logger);
            return ResultadoProcessamento.Invalido(Guid.Empty, Guid.Empty, MotivoInvalidacao.JsonInvalido);
        }

        return await ProcessarAsync(evento, cancellationToken);
    }

    public async Task<ResultadoProcessamento> ProcessarAsync(
        UserCreatedEvent evento,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evento);

        using var scope = logger.BeginScope(new Dictionary<string, object>
        {
            ["EventId"] = evento.EventId,
            ["CorrelationId"] = evento.CorrelationId
        });

        if (UserCreatedEventValidator.Validate(evento) is { } motivo)
        {
            LogEventoInvalido(logger, evento.EventId, evento.CorrelationId, motivo);
            return ResultadoProcessamento.Invalido(evento.EventId, evento.CorrelationId, motivo);
        }

        var reserva = await idempotencia.TryBeginAsync(evento.EventId, ConsumerNames.UserCreated, cancellationToken);

        if (reserva == IdempotencyReservation.AlreadyCompleted)
        {
            LogDuplicado(logger, evento.EventId, evento.CorrelationId);
            return ResultadoProcessamento.Duplicado(evento.EventId, evento.CorrelationId);
        }

        if (reserva != IdempotencyReservation.Reserved)
        {
            LogEmAndamento(logger, evento.EventId, evento.CorrelationId);
            throw new ProcessamentoEmAndamentoException(evento.EventId);
        }

        LogProcessando(logger, evento.EventId, evento.CorrelationId);

        var concluido = false;
        try
        {
            await emails.UpsertAsync(evento.UserId, evento.Email, evento.OccurredAt, cancellationToken);
            await boasVindas.NotifyAsync(evento, cancellationToken);
            await idempotencia.CompleteAsync(evento.EventId, ConsumerNames.UserCreated, cancellationToken);
            concluido = true;
        }
        finally
        {
            if (!concluido)
            {
                LogReservaLiberada(logger, evento.EventId, evento.CorrelationId);

                // CancellationToken.None: a liberação precisa acontecer mesmo se a execução foi cancelada.
                await idempotencia.AbortAsync(evento.EventId, ConsumerNames.UserCreated, CancellationToken.None);
            }
        }

        LogProcessado(logger, evento.EventId, evento.CorrelationId);
        return ResultadoProcessamento.Processado(evento.EventId, evento.CorrelationId);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Corpo de UserCreatedEvent ilegível ou fora do formato esperado")]
    private static partial void LogCorpoInvalido(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UserCreatedEvent inválido | EventId: {EventId} | CorrelationId: {CorrelationId} | Motivo: {Motivo}")]
    private static partial void LogEventoInvalido(ILogger logger, Guid eventId, Guid correlationId, MotivoInvalidacao motivo);

    [LoggerMessage(Level = LogLevel.Information, Message = "UserCreatedEvent duplicado ignorado | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogDuplicado(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "UserCreatedEvent em processamento por outra execução | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogEmAndamento(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Processando UserCreatedEvent | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogProcessando(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Processamento interrompido; reserva liberada para nova tentativa | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogReservaLiberada(ILogger logger, Guid eventId, Guid correlationId);

    [LoggerMessage(Level = LogLevel.Information, Message = "UserCreatedEvent processado | EventId: {EventId} | CorrelationId: {CorrelationId}")]
    private static partial void LogProcessado(ILogger logger, Guid eventId, Guid correlationId);
}
