namespace FCG.Notifications.Application.Notifications;

public enum StatusProcessamento
{
    /// <summary>Evento válido, notificação enviada e idempotência concluída.</summary>
    Processado,

    /// <summary>Evento já processado antes: nada foi enviado de novo.</summary>
    Duplicado,

    /// <summary>Evento fora do contrato. Falha permanente: não deve ser retentado.</summary>
    Invalido
}

/// <summary>
/// Resultado do processamento de um evento. Falhas transitórias (envio, persistência,
/// reserva em andamento) NÃO viram resultado: o processador lança exceção, para o
/// chamador (consumer ou Lambda) decidir a nova tentativa.
/// </summary>
/// <param name="Status">Desfecho do processamento.</param>
/// <param name="EventId">Identificador do evento (Guid.Empty se o corpo era ilegível).</param>
/// <param name="CorrelationId">Correlação do evento (Guid.Empty se o corpo era ilegível).</param>
/// <param name="Motivo">Preenchido somente quando o status é <see cref="StatusProcessamento.Invalido"/>.</param>
public sealed record ResultadoProcessamento(
    StatusProcessamento Status,
    Guid EventId,
    Guid CorrelationId,
    MotivoInvalidacao? Motivo = null)
{
    public static ResultadoProcessamento Processado(Guid eventId, Guid correlationId) =>
        new(StatusProcessamento.Processado, eventId, correlationId);

    public static ResultadoProcessamento Duplicado(Guid eventId, Guid correlationId) =>
        new(StatusProcessamento.Duplicado, eventId, correlationId);

    public static ResultadoProcessamento Invalido(Guid eventId, Guid correlationId, MotivoInvalidacao motivo) =>
        new(StatusProcessamento.Invalido, eventId, correlationId, motivo);
}