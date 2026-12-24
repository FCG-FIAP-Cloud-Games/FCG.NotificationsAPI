using FCG.Notifications.Application.Abstractions;

namespace FCG.Notifications.UnitTests.TestDoubles;

/// <summary>
/// Dublê de INotificationSender que grava a última mensagem enviada e conta os envios,
/// para os testes verificarem o que o WelcomeEmailService/consumer/processador produziu.
/// </summary>
public sealed class RecordingNotificationSender : INotificationSender
{
    private int _sendCount;

    public NotificationMessage? LastMessage { get; private set; }

    public int SendCount => _sendCount;

    public Task SendAsync(NotificationMessage message, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _sendCount);
        LastMessage = message;
        return Task.CompletedTask;
    }
}