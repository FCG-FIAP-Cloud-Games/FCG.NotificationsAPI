using FCG.Notifications.Application.Messaging.Contracts;

namespace FCG.Notifications.Application.Notifications;

/// <summary>
/// Porta de entrada do processamento de cadastro, independente de transporte
/// (RabbitMQ, SQS) e de hospedagem (API, Lambda). Contrato de falhas:
/// evento fora do contrato vira <see cref="StatusProcessamento.Invalido"/> (permanente, sem exceção);
/// qualquer exceção lançada é falha transitória e pode ser retentada.
/// </summary>
public interface IProcessadorUserCreated
{
    /// <summary>Processa o corpo bruto (JSON puro ou envelope MassTransit).</summary>
    Task<ResultadoProcessamento> ProcessarAsync(ReadOnlyMemory<byte> corpo, CancellationToken cancellationToken);

    /// <summary>Processa um evento já desserializado.</summary>
    Task<ResultadoProcessamento> ProcessarAsync(UserCreatedEvent evento, CancellationToken cancellationToken);
}