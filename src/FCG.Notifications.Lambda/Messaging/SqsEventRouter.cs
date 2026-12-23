using Amazon.Lambda.SQSEvents;
using FCG.Notifications.Lambda.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FCG.Notifications.Lambda.Messaging;

internal sealed class SqsEventRouter
{
    private readonly string _userQueue;
    private readonly string _paymentQueue;
    private readonly IServiceProvider _scope;

    public SqsEventRouter(SqsOptions options, IServiceProvider scope)
    {
        _userQueue = options.UserCreatedQueueArn
            ?? throw new InvalidOperationException("Sqs__UserCreatedQueueArn é obrigatório para roteamento.");
        _paymentQueue = options.PaymentProcessedQueueArn
            ?? throw new InvalidOperationException("Sqs__PaymentProcessedQueueArn é obrigatório para roteamento.");
        _scope = scope;
    }

    internal Task RouteAsync(SQSEvent.SQSMessage record)
    {
        if (string.Equals(record.EventSourceArn, _userQueue, StringComparison.Ordinal))
            return DispatchAsync(EventDeserializer.ReadUser(record.Body));

        if (string.Equals(record.EventSourceArn, _paymentQueue, StringComparison.Ordinal))
            return DispatchAsync(EventDeserializer.ReadPayment(record.Body));

        throw new InvalidDataException("Fila SQS de origem ausente ou desconhecida.");
    }

    private async Task DispatchAsync<T>(T message)
    {
        // Os adaptadores do EP02 devem concluir a Task somente após sucesso confirmado.
        try
        {
            var process = _scope.GetRequiredService<Func<T, Task>>();
            await process(message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // O runtime pode registrar a exceção propagada. Não anexar detalhes do processador.
            throw new InvalidOperationException($"Falha no processamento de {typeof(T).Name}.");
        }
    }
}
