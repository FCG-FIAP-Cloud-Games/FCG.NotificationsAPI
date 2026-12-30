using Microsoft.Extensions.Logging;

namespace FCG.Notifications.UnitTests.TestDoubles;

/// <summary>
/// Logger que guarda as mensagens já formatadas, para os testes verificarem
/// o que foi (e o que não foi) escrito nos logs.
/// </summary>
public sealed class ListLogger<T> : ILogger<T>
{
    private readonly List<string> _mensagens = [];
    private readonly List<object> _scopes = [];

    public IReadOnlyList<string> Mensagens => _mensagens;
    public IReadOnlyList<object> Scopes => _scopes;

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
    {
        _scopes.Add(state);
        return ScopeVazio.Instance;
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        _mensagens.Add(formatter(state, exception));

    private sealed class ScopeVazio : IDisposable
    {
        public static ScopeVazio Instance { get; } = new();

        public void Dispose() { }
    }
}
