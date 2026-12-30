namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Outra execução já reservou o evento e ainda não concluiu. É uma falha
/// transitória: o chamador deve tentar de novo mais tarde (o evento pode
/// acabar concluído ou liberado pela outra execução).
/// </summary>
public sealed class ProcessamentoEmAndamentoException : Exception
{
    public ProcessamentoEmAndamentoException(Guid eventId)
        : base($"O evento {eventId} está em processamento por outra execução.")
    {
        EventId = eventId;
    }

    public Guid EventId { get; }
}