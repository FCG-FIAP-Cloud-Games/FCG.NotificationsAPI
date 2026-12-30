using System.Collections.Concurrent;
using FCG.Notifications.Application.Abstractions;

namespace FCG.Notifications.UnitTests.TestDoubles;

/// <summary>
/// Dublê de <see cref="IIdempotencyStore"/> em memória: reserva atômica por (EventId, consumidor),
/// conclusão e liberação. Expõe contadores para os testes verificarem o que aconteceu.
/// </summary>
public sealed class InMemoryIdempotencyStore : IIdempotencyStore
{
    private enum Estado
    {
        EmAndamento,
        Concluido
    }

    private readonly ConcurrentDictionary<(Guid, string), Estado> _estados = new();
    private int _aborts;

    /// <summary>Quantas vezes uma reserva foi liberada.</summary>
    public int Aborts => _aborts;

    /// <summary>Quantas reservas existem agora (em andamento ou concluídas).</summary>
    public int Total => _estados.Count;

    public bool EstaConcluido(Guid eventId, string consumerName) =>
        _estados.TryGetValue((eventId, consumerName), out var estado) && estado == Estado.Concluido;

    public Task<IdempotencyReservation> TryBeginAsync(Guid eventId, string consumerName, CancellationToken cancellationToken)
    {
        var chave = (eventId, consumerName);

        if (_estados.TryAdd(chave, Estado.EmAndamento))
        {
            return Task.FromResult(IdempotencyReservation.Reserved);
        }

        var concluido = _estados.TryGetValue(chave, out var estado) && estado == Estado.Concluido;
        return Task.FromResult(concluido ? IdempotencyReservation.AlreadyCompleted : IdempotencyReservation.InProgress);
    }

    public Task CompleteAsync(Guid eventId, string consumerName, CancellationToken cancellationToken)
    {
        _estados[(eventId, consumerName)] = Estado.Concluido;
        return Task.CompletedTask;
    }

    public Task AbortAsync(Guid eventId, string consumerName, CancellationToken cancellationToken)
    {
        _estados.TryRemove((eventId, consumerName), out _);
        Interlocked.Increment(ref _aborts);
        return Task.CompletedTask;
    }
}