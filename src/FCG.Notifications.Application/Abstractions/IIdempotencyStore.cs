namespace FCG.Notifications.Application.Abstractions;

/// <summary>
/// Resultado da tentativa de reservar um evento para processamento.
/// </summary>
public enum IdempotencyReservation
{
    /// <summary>Primeira execução: quem recebeu esta resposta deve processar o evento.</summary>
    Reserved,

    /// <summary>O evento já foi processado com sucesso: não deve ser processado de novo.</summary>
    AlreadyCompleted,

    /// <summary>Outra execução está processando o evento neste momento.</summary>
    InProgress
}

/// <summary>
/// Porta de idempotência independente de banco e de nuvem. Diferente do
/// <see cref="IInboxStore"/> (que exige transação EF), esta porta separa
/// "reservar", "concluir" e "liberar", o que permite recuperação de falhas
/// em execuções efêmeras (Lambda). A implementação persistente fica a cargo
/// do card de confiabilidade (EP02-04); aqui existe só o contrato e um dublê
/// em memória nos testes.
/// </summary>
public interface IIdempotencyStore
{
    /// <summary>Tenta reservar o evento para o consumidor informado.</summary>
    Task<IdempotencyReservation> TryBeginAsync(Guid eventId, string consumerName, CancellationToken cancellationToken);

    /// <summary>Marca o evento como processado com sucesso.</summary>
    Task CompleteAsync(Guid eventId, string consumerName, CancellationToken cancellationToken);

    /// <summary>Libera a reserva após uma falha, para permitir nova tentativa.</summary>
    Task AbortAsync(Guid eventId, string consumerName, CancellationToken cancellationToken);
}